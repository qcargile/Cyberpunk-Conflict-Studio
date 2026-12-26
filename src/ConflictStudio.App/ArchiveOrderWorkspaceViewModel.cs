using ConflictStudio.Core;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace ConflictStudio.App;

internal enum ArchivePlacement { Top, Bottom, Up, Down, Before, After }

internal enum ArchiveMutation { Refused, Preserved, Uncertain, Applied, Restored, RolledBack }

public sealed class ArchiveOrderWorkspaceViewModel : INotifyPropertyChanged
{
    private readonly Func<Mo2ArchiveWriteTarget?, IArchiveOrderWriter> _writerFactory;
    private readonly Func<string, string, Mo2ArchiveProfile> _profileScanner;
    private ArchiveOrderObservation? _observation;
    private ArchiveOrderPreview? _preview;
    private Mo2ArchiveProfile? _profile;
    private Mo2ArchiveWriteTarget? _profileTarget;
    private string? _profileManagerRoot;
    private Func<Mo2ArchiveProfile>? _profileRefresh;
    private Mo2ArchiveProfile? _prioritySource;
    private bool _pinCurrent;
    private bool _returnToInherited;
    private string? _decisionDirectory;
    private string[] _proposedOrder = [];
    private string[] _baselineOrder = [];
    private bool _canApply;
    private bool _canUndo;
    private bool _canReset;
    private ArchiveOrderApplyResult? _lastApply;
    private Mo2Archive[]? _savedOwners;
    private IArchiveOrderWriter? _lastWriter;
    private string? _lastTargetPath;
    private ResourceProvider[] _resourceProviders = [];
    private string? _resourceEvidenceProfileId;
    private string? _resourceEvidenceInstallationId;
    private string? _profileInstallationId;
    private ArchiveWinnerDelta[] _winnerDeltas = [];
    private string[] _unreadableArchives = [];
    private bool _unknownImpactAcknowledged;
    private string _previewStatus = "Scan an archive folder to prepare an order change.";
    private int _operationActive;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal ArchiveMutation LastMutation { get; private set; }
    internal string? BackupPath => _lastApply?.BackupPath;

    public ArchiveOrderWorkspaceViewModel() : this(CreateWriter, ScanManagedProfile) { }

    public ArchiveOrderWorkspaceViewModel(Func<ArchiveOrderWriter> writerFactory) : this(_ => writerFactory(), ScanManagedProfile) { }

    internal ArchiveOrderWorkspaceViewModel(Func<ArchiveOrderWriter> writerFactory, Func<string, string, Mo2ArchiveProfile> profileScanner) : this(_ => writerFactory(), profileScanner) { }

    internal ArchiveOrderWorkspaceViewModel(Func<Mo2ArchiveWriteTarget?, IArchiveOrderWriter> writerFactory, Func<string, string, Mo2ArchiveProfile> profileScanner)
    {
        _writerFactory = writerFactory ?? throw new ArgumentNullException(nameof(writerFactory));
        _profileScanner = profileScanner ?? throw new ArgumentNullException(nameof(profileScanner));
    }

    public bool CanApply
    {
        get => _canApply;
        private set
        {
            Set(ref _canApply, value);
            OnPropertyChanged(nameof(HasPendingOrder));
        }
    }

    public bool HasPendingOrder => CanApply || CanReset || _preview is not null;

    public string? SaveRestriction => _profileTarget?.WriteBlockedReason ?? _observation?.WriteBlockedReason;
    public bool CanCreateOrder => _profile is { Archives.Length: > 0 } && SaveRestriction is null
        && _observation is { OrderFileSha256: null } && _profile.OrderEvidence?.Kind != ArchiveOrderEvidenceKind.Unresolved;
    public ArchiveOrderFallback? Inheritance => _profileTarget is not null && SaveRestriction is null
        && _profile?.OrderEvidence is { SourcePath: { } path, InheritedOrder: { } fallback }
        && string.Equals(path, _profileTarget.ModlistPath, StringComparison.OrdinalIgnoreCase)
        && fallback.Evidence.Kind != ArchiveOrderEvidenceKind.Unresolved
        ? fallback : null;
    public bool ReturningToInherited => _returnToInherited;
    public bool LastSaveRemovedOverride => _lastApply?.RemovedOverride == true;
    public string[] ProposedUnlisted => _returnToInherited ? Inheritance?.Evidence.UnlistedArchives ?? [] : [];
    public string ApplyLabel => _returnToInherited ? "Remove override" : _pinCurrent ? "Create order" : "Apply order";

    private void SetPersistenceIntent(bool create, bool remove)
    {
        _pinCurrent = create;
        _returnToInherited = remove;
        OnPropertyChanged(nameof(ApplyLabel));
        OnPropertyChanged(nameof(ReturningToInherited));
    }

    public string WriteDestination => _profileTarget is null ? string.Empty
        : SaveRestriction ?? (_profileTarget.ManagerKind == ModManagerKind.Mo2 && _profileTarget.Provider == "Profile archive order"
            ? $"This profile only · {_profileTarget.ModlistPath}"
            : _profileTarget.ManagerKind == ModManagerKind.Manual
                ? $"Game installation · {_profileTarget.ModlistPath}"
                : $"May affect other profiles · {_profileTarget.ModlistPath}");

    public string PreviewStatus
    {
        get => _previewStatus;
        private set => Set(ref _previewStatus, value);
    }

    public IReadOnlyList<string> ProposedOrder => _proposedOrder;

    public bool CanReset
    {
        get => _canReset;
        private set
        {
            if (Set(ref _canReset, value)) OnPropertyChanged(nameof(HasPendingOrder));
        }
    }

    public bool HasUnknownImpact => _unreadableArchives.Length > 0;

    public bool UnknownImpactAcknowledged
    {
        get => _unknownImpactAcknowledged;
        set
        {
            if (!Set(ref _unknownImpactAcknowledged, value)) return;
            bool repairReady = _profile?.OrderEvidence?.IsRepairableLegacyOrder == true;
            if (_observation is not null && (HasPendingOrder || repairReady)) PreviewOrder();
        }
    }

    public void ClearProfileState()
    {
        SetPersistenceIntent(false, false);
        _prioritySource = null;
        _observation = null;
        _preview = null;
        _profile = null;
        _profileTarget = null;
        _profileManagerRoot = null;
        _decisionDirectory = null;
        _proposedOrder = [];
        _baselineOrder = [];
        _resourceProviders = [];
        _resourceEvidenceProfileId = null;
        _resourceEvidenceInstallationId = null;
        _profileInstallationId = null;
        _winnerDeltas = [];
        _unreadableArchives = [];
        _unknownImpactAcknowledged = false;
        ClearUndo();
        CanApply = false;
        CanReset = false;
        PreviewStatus = "Run the complete profile scan before changing archive order.";
        OnPropertyChanged(nameof(ProposedOrder));
        OnPropertyChanged(nameof(WinnerDeltas));
        OnPropertyChanged(nameof(HasUnknownImpact));
        OnPropertyChanged(nameof(UnknownImpactAcknowledged));
    }

    public bool CanUndo
    {
        get => _canUndo;
        private set => Set(ref _canUndo, value);
    }

    public IReadOnlyList<ArchiveWinnerDelta> WinnerDeltas => _winnerDeltas;

    public void LoadProfile(Mo2ArchiveProfile profile, Mo2ArchiveWriteTarget target, string mo2Root, Func<Mo2ArchiveProfile>? profileRefresh = null, string? installationId = null, bool preserveUndo = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(target);
        bool keepUndo = preserveUndo && CanUndo && _profile is not null && _profileTarget is not null
            && string.Equals(_profileInstallationId, installationId ?? ProfileInstallationIdentity.Create(mo2Root), StringComparison.Ordinal)
            && string.Equals(_profileTarget.ExpectedProfileId, target.ExpectedProfileId, StringComparison.Ordinal)
            && string.Equals(_profile.ProfileName, profile.ProfileName, StringComparison.Ordinal)
            && string.Equals(Path.GetFullPath(_profileTarget.ModlistPath), Path.GetFullPath(target.ModlistPath), StringComparison.OrdinalIgnoreCase)
            && _profileTarget.ManagerKind == target.ManagerKind;
        ArchiveOrderObservation observation = Observe(profile, target);
        _profile = profile;
        _profileTarget = target;
        OnPropertyChanged(nameof(WriteDestination));
        _profileManagerRoot = Path.GetFullPath(mo2Root);
        _profileInstallationId = installationId ?? ProfileInstallationIdentity.Create(mo2Root);
        _profileRefresh = profileRefresh ?? (() => _profileScanner(_profileManagerRoot, profile.ProfileModlistPath));
        if (!keepUndo) ClearUndo();
        _resourceEvidenceProfileId = null;
        _resourceEvidenceInstallationId = null;
        _resourceProviders = [];
        _observation = observation;
        SetPersistenceIntent(false, false);
        _decisionDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cyberpunk Conflict Studio");
        _baselineOrder = _observation.EffectiveOrder.ToArray();
        _prioritySource = null;
        _proposedOrder = _baselineOrder.ToArray();
        _preview = null;
        _winnerDeltas = [];
        OnPropertyChanged(nameof(WinnerDeltas));
        _unreadableArchives = [];
        _unknownImpactAcknowledged = false;
        CanApply = false;
        CanReset = false;
        string manager = target.ManagerKind switch { ModManagerKind.Vortex => "Vortex", ModManagerKind.Manual => "deployed game", _ => "MO2" };
        PreviewStatus = $"Scanned archive order for {manager}. Preview changes before applying to {target.Provider}.";
        OnPropertyChanged(nameof(ProposedOrder));
        OnPropertyChanged(nameof(HasUnknownImpact));
        OnPropertyChanged(nameof(UnknownImpactAcknowledged));
    }

    public void PreviewPersistence(bool remove)
    {
        if (remove && Inheritance is null || !remove && !CanCreateOrder)
            throw new ArchiveOrderException(SaveRestriction ?? "Scan this installation again before changing its archive order.");
        SetProposedOrder(remove ? Inheritance!.Order : _baselineOrder);
        SetPersistenceIntent(!remove, remove);
        CanReset = true;
        PreviewOrder();
    }

    public void SetMo2PriorityOrder()
    {
        if (_profileTarget?.ManagerKind != ModManagerKind.Mo2 || _profile?.OrderEvidence?.Mo2Priority is not { } priority)
            throw new ArchiveOrderException("Scan an MO2 profile before previewing its priority.");
        SetProposedOrder(priority.ProposedOrder);
        _prioritySource = _profile;
    }

    public void SetProposedOrder(IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        SetPersistenceIntent(false, false);
        _proposedOrder = order.ToArray();
        _prioritySource = null;
        if (_unknownImpactAcknowledged)
        {
            _unknownImpactAcknowledged = false;
            OnPropertyChanged(nameof(UnknownImpactAcknowledged));
        }
        _preview = null;
        _winnerDeltas = [];
        CanApply = false;
        CanReset = _baselineOrder.Length > 0 && !_proposedOrder.SequenceEqual(_baselineOrder, StringComparer.OrdinalIgnoreCase);
        PreviewStatus = CanReset ? "Order changed. Preview it before applying."
            : _profile?.OrderEvidence?.IsRepairableLegacyOrder == true ? "A complete repair draft is ready to preview and apply."
            : _profile?.OrderEvidence?.IgnoredEntries.Length > 0 && _observation?.PreserveInactiveArchives != true ? "Inactive archive-order lines are ready to clean."
            : "The proposed order matches the scanned order.";
        OnPropertyChanged(nameof(ProposedOrder));
        OnPropertyChanged(nameof(WinnerDeltas));
    }

    public void ResetProposedOrder()
    {
        _prioritySource = null;
        SetPersistenceIntent(false, false);
        _unknownImpactAcknowledged = false;
        OnPropertyChanged(nameof(UnknownImpactAcknowledged));
        _proposedOrder = _baselineOrder.ToArray();
        _preview = null;
        _winnerDeltas = [];
        CanApply = false;
        CanReset = false;
        PreviewStatus = "Proposed changes were reset to the scanned order.";
        OnPropertyChanged(nameof(ProposedOrder));
        OnPropertyChanged(nameof(WinnerDeltas));
    }

    public void SetResourceProviders(string profileId, IReadOnlyList<ResourceProvider> providers) => SetResourceProviders(null, profileId, providers);

    public void SetUnreadableArchives(IReadOnlyList<string> archives)
    {
        ArgumentNullException.ThrowIfNull(archives);
        _unreadableArchives = archives.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _unknownImpactAcknowledged = false;
        OnPropertyChanged(nameof(HasUnknownImpact));
        OnPropertyChanged(nameof(UnknownImpactAcknowledged));
    }

    public void SetResourceProviders(string? installationId, string profileId, IReadOnlyList<ResourceProvider> providers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentNullException.ThrowIfNull(providers);
        _resourceEvidenceProfileId = profileId;
        _resourceEvidenceInstallationId = installationId;
        _resourceProviders = providers.ToArray();
    }

    public void Move(int index, int offset)
    {
        int destination = index + offset;
        if (index < 0 || index >= _proposedOrder.Length || destination < 0 || destination >= _proposedOrder.Length) return;
        string[] order = _proposedOrder.ToArray();
        (order[index], order[destination]) = (order[destination], order[index]);
        SetProposedOrder(order);
    }

    public void MoveTo(int sourceIndex, int destinationIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= _proposedOrder.Length || destinationIndex < 0 || destinationIndex >= _proposedOrder.Length || sourceIndex == destinationIndex) return;
        List<string> order = _proposedOrder.ToList();
        string archive = order[sourceIndex];
        order.RemoveAt(sourceIndex);
        order.Insert(destinationIndex, archive);
        SetProposedOrder(order);
    }

    public void MoveMany(IReadOnlyList<string> archives, string target)
    {
        ArgumentNullException.ThrowIfNull(archives);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        HashSet<string> selected = archives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0 || selected.Contains(target)) return;
        int targetPosition = Array.FindIndex(_proposedOrder, value => string.Equals(value, target, StringComparison.OrdinalIgnoreCase));
        int[] selectedPositions = _proposedOrder.Select((value, index) => (value, index)).Where(value => selected.Contains(value.value)).Select(value => value.index).ToArray();
        if (targetPosition < 0 || selectedPositions.Length == 0) return;
        bool moveDown = selectedPositions.All(value => value < targetPosition);
        bool moveUp = selectedPositions.All(value => value > targetPosition);
        if (!moveDown && !moveUp) return;
        Place(archives, moveDown ? ArchivePlacement.After : ArchivePlacement.Before, target);
    }

    internal void Place(IReadOnlyList<string> archives, ArchivePlacement placement, string? target = null)
    {
        HashSet<string> selected = archives.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0) throw new ArchiveOrderException("Select one or more archives to move.");
        string[] moving = _proposedOrder.Where(selected.Contains).ToArray();
        if (moving.Length != selected.Count) throw new ArchiveOrderException("Select regular archives only. REDmods follow their deployment order.");
        if (placement is ArchivePlacement.Up or ArchivePlacement.Down)
        {
            string[] shifted = _proposedOrder.ToArray();
            int offset = placement == ArchivePlacement.Up ? -1 : 1;
            for (int index = offset < 0 ? 1 : shifted.Length - 2; index >= 0 && index < shifted.Length; index -= offset)
            {
                if (selected.Contains(shifted[index]) && !selected.Contains(shifted[index + offset]))
                    (shifted[index], shifted[index + offset]) = (shifted[index + offset], shifted[index]);
            }
            if (!shifted.SequenceEqual(_proposedOrder, StringComparer.OrdinalIgnoreCase)) SetProposedOrder(shifted);
            return;
        }
        List<string> remaining = _proposedOrder.Where(value => !selected.Contains(value)).ToList();
        int destination = placement switch
        {
            ArchivePlacement.Top => 0,
            ArchivePlacement.Bottom => remaining.Count,
            _ => remaining.FindIndex(value => string.Equals(value, target, StringComparison.OrdinalIgnoreCase))
        };
        if (destination < 0) throw new ArchiveOrderException("Choose a destination outside the selection.");
        if (placement == ArchivePlacement.After) destination++;
        remaining.InsertRange(destination, moving);
        if (!remaining.SequenceEqual(_proposedOrder, StringComparer.OrdinalIgnoreCase)) SetProposedOrder(remaining);
    }

    public void PreviewOrder()
    {
        if (_observation is null) throw new ArchiveOrderException("Scan an archive folder before previewing an order.");
        if (!string.Equals(_resourceEvidenceProfileId, _observation.ProfileId, StringComparison.Ordinal) || _profile is not null && !string.Equals(_resourceEvidenceInstallationId, _profileInstallationId, StringComparison.Ordinal))
        {
            _preview = null;
            CanApply = false;
            PreviewStatus = "File-conflict information is missing for this profile. Run the complete profile scan before changing archive order.";
            return;
        }
        _preview = ArchiveOrderPlanner.CreatePreview(_observation, _proposedOrder) with { RemoveOverride = _returnToInherited };
        bool repairRequired = _profile?.OrderEvidence?.IsRepairableLegacyOrder == true;
        int inactiveEntries = _observation.PreserveInactiveArchives ? 0 : _profile?.OrderEvidence?.IgnoredEntries.Length ?? 0;
        int unlistedArchives = _profile?.OrderEvidence?.UnlistedArchives.Length ?? 0;
        _winnerDeltas = ArchiveOrderImpactAnalyzer.Analyze(_resourceProviders, _observation.EffectiveOrder, _proposedOrder, _profile?.OrderEvidence?.UnlistedArchives, _unreadableArchives, ProposedUnlisted, repairRequired ? ArchiveOrderProblemLane.Legacy : ArchiveOrderProblemLane.None);
        OnPropertyChanged(nameof(WinnerDeltas));
        bool maintenanceRequired = inactiveEntries > 0 || unlistedArchives > 0;
        if (_preview.ChangedArchives.Length == 0 && !repairRequired && !maintenanceRequired && !_pinCurrent && !_returnToInherited)
        {
            _preview = null;
            _winnerDeltas = [];
            CanApply = false;
            CanReset = false;
            PreviewStatus = "The proposed order matches the scanned order.";
            OnPropertyChanged(nameof(WinnerDeltas));
            return;
        }
        UnknownArchiveOrderImpact unknownImpact = ArchiveUnknownImpactPolicy.Evaluate(_observation.EffectiveOrder, _proposedOrder, _unreadableArchives);
        if (unknownImpact == UnknownArchiveOrderImpact.BlockedCrossing)
        {
            CanApply = false;
            PreviewStatus = "This move passes an archive that Conflict Studio cannot read, so it cannot check which files would win. Repair that archive before applying this change.";
            return;
        }
        if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement && !UnknownImpactAcknowledged)
        {
            CanApply = false;
            PreviewStatus = "Some effects of this change cannot be previewed because an archive could not be read. Use the checkbox to acknowledge this before applying.";
            return;
        }
        if (SaveRestriction is { } reason)
        {
            CanApply = false;
            PreviewStatus = reason;
            return;
        }
        if (_pinCurrent || _returnToInherited)
        {
            var inherited = Inheritance?.Evidence;
            string source = inherited?.SourcePath is null ? "game filename order" : $"{inherited.Provider} · {inherited.SourcePath}";
            PreviewStatus = _returnToInherited
                ? $"Remove this override and use {source}. Winner differences: {_winnerDeltas.Length:N0}."
                : "Save the current sequence. New archives will follow the listed ones until you place them.";
            if (_returnToInherited && ProposedUnlisted.Length > 0) PreviewStatus += " Some inherited positions are uncertain.";
            if (_profileTarget?.ManagerKind == ModManagerKind.Vortex && _pinCurrent) PreviewStatus += " Resetting to default in Vortex can remove the list.";
            if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement) PreviewStatus += " Some effects cannot be previewed.";
            CanApply = true;
            return;
        }
        if (repairRequired)
        {
            PreviewStatus = $"Duplicate entries made the original winners uncertain. This repair establishes {_winnerDeltas.Length:N0} winners in the preview.";
            if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement) PreviewStatus += " You acknowledged that some effects cannot be previewed.";
            CanApply = true;
            return;
        }
        if (maintenanceRequired)
        {
            if (unlistedArchives > 0 && inactiveEntries > 0) PreviewStatus = $"This adds {unlistedArchives:N0} unlisted archive{(unlistedArchives == 1 ? string.Empty : "s")} and removes {inactiveEntries:N0} inactive archive-order line{(inactiveEntries == 1 ? string.Empty : "s")}. Review the order before applying.";
            else if (unlistedArchives > 0) PreviewStatus = $"This adds {unlistedArchives:N0} unlisted archive{(unlistedArchives == 1 ? string.Empty : "s")} to the managed order. Review the order before applying.";
            else PreviewStatus = inactiveEntries == 1 ? "This removes 1 inactive archive-order line." : $"This removes {inactiveEntries:N0} inactive archive-order lines.";
            int unresolved = _winnerDeltas.Count(delta => delta.BeforeWinner == "Unresolved");
            if (_preview.ChangedArchives.Length > 0) PreviewStatus += $" Active archive positions changed: {_preview.ChangedArchives.Length:N0}.";
            PreviewStatus += $" Known winner changes: {_winnerDeltas.Length - unresolved:N0}.";
            if (unresolved > 0) PreviewStatus += $" Previously unresolved winners: {unresolved:N0}.";
            if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement) PreviewStatus += " You acknowledged that some effects cannot be previewed.";
            CanApply = true;
            return;
        }
        int changed = _preview.ChangedArchives.Length;
        string positions = changed == 1 ? "1 archive position" : $"{changed} archive positions";
        string winners = _winnerDeltas.Length == 1 ? "1 shared file" : $"{_winnerDeltas.Length} shared files";
        PreviewStatus = _winnerDeltas.Length == 0
            ? $"This changes {positions}. No winner changes were detected in the readable files."
            : $"This changes {positions} and which archives supply {winners}. Review the before-and-after changes before applying.";
        if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement) PreviewStatus += " You acknowledged that some effects cannot be previewed.";
        CanApply = true;
    }

    public void BlockPreview(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        _preview = null;
        _winnerDeltas = [];
        CanApply = false;
        PreviewStatus = reason;
        OnPropertyChanged(nameof(WinnerDeltas));
    }

    public void ApplyOrder()
    {
        EnterOperation();
        try { ApplyOrderCore(); }
        finally { ExitOperation(); }
    }

    private void ApplyOrderCore()
    {
        LastMutation = ArchiveMutation.Refused;
        if (_preview is null || _observation is null || _decisionDirectory is null) throw new ArchiveOrderException("Preview an archive order before applying it.");
        UnknownArchiveOrderImpact unknownImpact = ArchiveUnknownImpactPolicy.Evaluate(_observation.EffectiveOrder, _preview.ProposedOrder, _unreadableArchives);
        if (unknownImpact == UnknownArchiveOrderImpact.BlockedCrossing) throw new ArchiveOrderException("This move passes an archive that Conflict Studio cannot read. Repair that archive before applying.");
        if (unknownImpact == UnknownArchiveOrderImpact.RequiresAcknowledgement && !UnknownImpactAcknowledged) throw new ArchiveOrderException("Use the checkbox to acknowledge that some effects cannot be previewed because an archive could not be read.");
        if (SaveRestriction is { } restriction) throw new ArchiveOrderException(restriction);
        RefreshAndRequireWriteTarget(checkPriority: true);
        IArchiveOrderWriter writer = _writerFactory(_profileTarget);
        ArchiveFingerprint[] currentArchives = CurrentArchiveFingerprints();
        ArchiveOrderApplyResult result;
        FileStream? priorityLease = null;
        LastMutation = ArchiveMutation.Uncertain;
        try
        {
            result = writer is ArchiveOrderWriter archiveWriter
                ? archiveWriter.Apply(_preview, currentArchives, () => RefreshArchiveFingerprintsForCommit(out priorityLease))
                : writer.Apply(_preview, currentArchives);
        }
        catch
        {
            if (_profileTarget?.ManagerKind != ModManagerKind.Vortex && PreviousOrderStillPresent(_observation))
                LastMutation = ArchiveMutation.Preserved;
            throw;
        }
        finally { priorityLease?.Dispose(); }
        ClearUndo();
        _prioritySource = null;
        if (_profile is not null && _profileTarget is not null)
        {
            try
            {
                RequireNoCrossManagerDeployment();
                if (_profileTarget.ManagerKind == ModManagerKind.Vortex || _profile.OrderEvidence is not null)
                {
                    if (_profileRefresh is null) throw new ArchiveOrderException("The manager profile refresh is unavailable for post-write verification.");
                    var verified = _profileRefresh();
                    if (_profileTarget.ManagerKind == ModManagerKind.Vortex) _profileTarget = RefreshVortexWriteTarget(_profileTarget);
                    else if (_profileTarget.ManagerKind == ModManagerKind.Mo2)
                        RequireSameWriteTarget(_profileTarget, Mo2ArchiveWriteTargetResolver.Resolve(_profileManagerRoot!, verified.OrderEvidence));
                    RequireSameInventoryOwner(verified);
                    if (verified.OrderEvidence is { } source)
                    {
                        var expectedPath = result.RemovedOverride ? Inheritance?.Evidence.SourcePath : _profileTarget.ModlistPath;
                        if (source.Kind == ArchiveOrderEvidenceKind.Unresolved || !string.Equals(source.SourcePath, expectedPath, StringComparison.OrdinalIgnoreCase))
                            throw new ArchiveOrderException("The expected archive order did not become active. Scan again to check the winning source.");
                    }
                    _profile = verified;
                }
                _observation = Observe(_profile, _profileTarget);
                if (_observation.WriteBlockedReason is { } blocked) throw new ArchiveOrderException(blocked);
                if (!_observation.EffectiveOrder.SequenceEqual(_proposedOrder, StringComparer.OrdinalIgnoreCase)) throw new ArchiveOrderException("The managed archive order changed during post-write verification.");
            }
            catch (Exception exception)
            {
                try { writer.RestorePrevious(result, _profileTarget.ModlistPath); }
                catch (Exception rollbackException) { throw new ArchiveOrderException($"Post-write verification failed: {exception.Message} Automatic rollback also failed: {rollbackException.Message}"); }
                LastMutation = ArchiveMutation.RolledBack;
                ClearCompletedProposal();
                if (_profileRefresh is not null)
                {
                    _profile = _profileRefresh();
                    if (_profileTarget.ManagerKind == ModManagerKind.Vortex) _profileTarget = RefreshVortexWriteTarget(_profileTarget);
                    _observation = Observe(_profile, _profileTarget);
                    _proposedOrder = _observation.EffectiveOrder.ToArray();
                    _baselineOrder = _proposedOrder.ToArray();
                    PreviewStatus = "Post-write verification failed. The previous archive order was restored.";
                    OnPropertyChanged(nameof(ProposedOrder));
                }
                throw new ArchiveOrderException($"Post-write verification failed and the previous archive order was restored: {exception.Message}");
            }
            LastMutation = ArchiveMutation.Applied;
            _lastWriter = writer;
            _lastApply = result;
            _savedOwners = _profileTarget.ManagerKind == ModManagerKind.Mo2 ? _profile.Archives : null;
            _lastTargetPath = Path.Combine(_observation.DirectoryPath, _observation.OrderFileName);
            CanUndo = true;
            ClearCompletedProposal();
            _baselineOrder = _observation.EffectiveOrder.ToArray();
            PreviewStatus = result.RemovedOverride ? "The override was removed and the inherited order was verified." : $"The managed {_profileTarget.ManagerKind} order was written and verified.";
        }
        else throw new ArchiveOrderException("The managed profile is unavailable after applying the archive order.");
    }

    private static bool PreviousOrderStillPresent(ArchiveOrderObservation observation)
    {
        try
        {
            using FileStream stream = File.OpenRead(Path.Combine(observation.DirectoryPath, observation.OrderFileName));
            return string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), observation.OrderFileSha256, StringComparison.Ordinal);
        }
        catch (FileNotFoundException) { return observation.OrderFileSha256 is null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    private void ClearCompletedProposal()
    {
        SetPersistenceIntent(false, false);
        _preview = null;
        CanApply = false;
        CanReset = false;
        _winnerDeltas = [];
        OnPropertyChanged(nameof(WinnerDeltas));
    }

    public void UndoLastApply()
    {
        EnterOperation();
        try { UndoLastApplyCore(); }
        finally { ExitOperation(); }
    }

    private void UndoLastApplyCore()
    {
        LastMutation = ArchiveMutation.Refused;
        if (_lastApply is null || _lastTargetPath is null) throw new ArchiveOrderException("There is no archive order change to undo.");
        if (_lastWriter is null) throw new ArchiveOrderException("The archive order writer is unavailable for undo.");
        RefreshAndRequireWriteTarget();
        LastMutation = ArchiveMutation.Uncertain;
        if (_lastWriter is ArchiveOrderWriter physical)
        {
            physical.RestorePrevious(_lastApply, _lastTargetPath, () =>
            {
                RequireNoCrossManagerDeployment();
                if (_profileTarget?.ManagerKind == ModManagerKind.Mo2 && _profileRefresh is not null)
                {
                    var current = _profileRefresh();
                    RequireSameWriteTarget(_profileTarget, Mo2ArchiveWriteTargetResolver.Resolve(_profileManagerRoot!, current.OrderEvidence));
                    RequireMatchingInputs(current);
                    if (_savedOwners is not null) RequireSameInventoryOwner(current, _savedOwners);
                    _lastApply.RequireUndoInputs(current.Archives.Select(archive => new ArchiveFingerprint(archive.ArchiveName, archive.Size, archive.Sha256)).ToArray(), current.OrderEvidence);
                }
                else _lastApply.RequireUndoInputs(CurrentArchiveFingerprints(), _profile?.OrderEvidence);
                RequireNoCrossManagerDeployment();
            });
        }
        else _lastWriter.RestorePrevious(_lastApply, _lastTargetPath);
        LastMutation = ArchiveMutation.Restored;
        ClearUndo();
        ClearCompletedProposal();
        if (_profile is not null && _profileTarget is not null)
        {
            if (_profileTarget.ManagerKind is ModManagerKind.Vortex or ModManagerKind.Mo2 || _profile.OrderEvidence is not null)
            {
                if (_profileRefresh is null) throw new ArchiveOrderException("The manager profile refresh is unavailable after undo.");
                _profile = _profileRefresh();
                if (_profileTarget.ManagerKind == ModManagerKind.Vortex) _profileTarget = RefreshVortexWriteTarget(_profileTarget);
            }
            _observation = Observe(_profile, _profileTarget);
            _proposedOrder = _observation.EffectiveOrder.ToArray();
            _baselineOrder = _proposedOrder.ToArray();
            OnPropertyChanged(nameof(ProposedOrder));
        }
        else throw new ArchiveOrderException("The managed profile is unavailable after restoring the archive order.");
        PreviewStatus = "Undo complete. Preview any new order before applying.";
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private ArchiveFingerprint[] CurrentArchiveFingerprints()
    {
        if (_profile is not null && _profileTarget?.ManagerKind == ModManagerKind.Manual)
        {
            string directory = Path.GetDirectoryName(_profileTarget.ModlistPath)!;
            return Directory.EnumerateFiles(directory, "*.archive", SearchOption.TopDirectoryOnly).OrderBy(Path.GetFileName, StringComparer.Ordinal).Select(path =>
            {
                using FileStream stream = File.OpenRead(path);
                return new ArchiveFingerprint(Path.GetFileName(path), stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
            }).ToArray();
        }
        if (_profile is not null) return _profile.Archives.Select(value => new ArchiveFingerprint(value.ArchiveName, value.Size, value.Sha256)).ToArray();
        if (_observation is null) return [];
        return Directory.EnumerateFiles(_observation.DirectoryPath, "*.archive", SearchOption.TopDirectoryOnly).Select(path =>
        {
            using FileStream stream = File.OpenRead(path);
            return new ArchiveFingerprint(Path.GetFileName(path), stream.Length, Convert.ToHexStringLower(SHA256.HashData(stream)));
        }).ToArray();
    }

    private ArchiveFingerprint[] RefreshArchiveFingerprintsForCommit(out FileStream? priorityLease)
    {
        priorityLease = null;
        if (_profileTarget?.ManagerKind != ModManagerKind.Mo2 || _profileRefresh is null)
        {
            var fingerprints = CurrentArchiveFingerprints();
            RequireNoCrossManagerDeployment();
            return fingerprints;
        }
        string? profilePath = _profile?.OrderEvidence?.Mo2ProfilePath ?? _prioritySource?.ProfileModlistPath;
        string[]? active = profilePath is null ? null : Mo2ProfileReader.ReadActiveProviders(profilePath);
        Mo2ArchiveProfile profile = _profileRefresh();
        RequireNoCrossManagerDeployment();
        Mo2ArchiveWriteTarget target = Mo2ArchiveWriteTargetResolver.Resolve(_profileManagerRoot!, profile.OrderEvidence);
        RequireSameWriteTarget(_profileTarget, target);
        RequireMatchingInputs(profile);
        RequireCurrentPriority(profile);
        if (profilePath is not null && active is not null)
        {
            priorityLease = File.OpenRead(profilePath);
            if (!active.SequenceEqual(Mo2ProfileReader.ReadActiveProviders(profilePath), StringComparer.OrdinalIgnoreCase))
                RejectStalePriority();
        }
        return profile.Archives.Select(value => new ArchiveFingerprint(value.ArchiveName, value.Size, value.Sha256)).ToArray();
    }

    private void RequireCurrentPriority(Mo2ArchiveProfile current)
    {
        if (_prioritySource is null) return;
        if (current.OrderEvidence?.Mo2Priority is { } priority
            && priority.ProposedOrder.SequenceEqual(_proposedOrder, StringComparer.OrdinalIgnoreCase)) return;
        RejectStalePriority();
    }

    private void RequireSameInventoryOwner(Mo2ArchiveProfile current, Mo2Archive[]? saved = null)
    {
        if (_profile is null || _profileTarget?.ManagerKind != ModManagerKind.Mo2) return;
        var owners = (saved ?? _profile.Archives).ToDictionary(value => value.ArchiveName, StringComparer.OrdinalIgnoreCase);
        if (string.Equals(current.ProfileModlistPath, _profile.ProfileModlistPath, StringComparison.OrdinalIgnoreCase)
            && current.Archives.Length == owners.Count
            && current.Archives.All(value => owners.TryGetValue(value.ArchiveName, out Mo2Archive? expected)
                && string.Equals(expected.Provider, value.Provider, StringComparison.OrdinalIgnoreCase)
                && string.Equals(expected.PhysicalPath, value.PhysicalPath, StringComparison.OrdinalIgnoreCase))) return;
        RejectStalePriority();
    }

    private void RequireMatchingInputs(Mo2ArchiveProfile current)
    {
        RequireSameInventoryOwner(current);
        if (!LegacyArchiveOrder.SameSource(_profile?.OrderEvidence, current.OrderEvidence)
            || _preview?.RemoveOverride == true && !LegacyArchiveOrder.SameSource(Inheritance?.Evidence, current.OrderEvidence?.InheritedOrder?.Evidence))
            throw new ArchiveOrderException("The archive order or its owner changed after the scan. Scan again before saving.");
    }

    private void RejectStalePriority()
    {
        const string reason = "MO2 priority or archive ownership changed. Scan again and preview the current priority.";
        BlockPreview(reason);
        throw new ArchiveOrderException(reason);
    }

    private void RefreshAndRequireWriteTarget(bool checkPriority = false)
    {
        if (_profile is null || _profileTarget is null || _profileRefresh is null) return;
        RequireNoCrossManagerDeployment();
        if (_profileTarget.ManagerKind == ModManagerKind.Manual) return;
        if (_profileTarget.ManagerKind == ModManagerKind.Vortex)
        {
            if (_profileTarget.ContextPath is null) throw new ArchiveOrderException("The Vortex manager context is unavailable.");
            VortexManagerContext context = VortexManagerContextStore.Read(_profileTarget.ContextPath);
            Mo2ArchiveWriteTarget vortexTarget = VortexArchiveWriteTargetResolver.Resolve(_profileTarget.ContextPath, context);
            RequireSameWriteTarget(_profileTarget, vortexTarget);
            _profileTarget = vortexTarget;
            return;
        }
        Mo2ArchiveProfile currentProfile = _profileRefresh();
        Mo2ArchiveWriteTarget currentTarget = Mo2ArchiveWriteTargetResolver.Resolve(_profileManagerRoot!, currentProfile.OrderEvidence);
        RequireSameWriteTarget(_profileTarget, currentTarget);
        RequireMatchingInputs(currentProfile);
        if (checkPriority) RequireCurrentPriority(currentProfile);
        _profile = currentProfile;
        _profileTarget = currentTarget;
    }

    private void RequireNoCrossManagerDeployment()
    {
        if (_profileTarget is null || _profileTarget.ManagerKind == ModManagerKind.Vortex || string.IsNullOrWhiteSpace(_profileTarget.GameRoot)) return;
        string contextPath = _profileTarget.CrossManagerContextPath ?? VortexDeploymentGuard.DefaultContextPath;
        VortexDeploymentGuard.RequireNoDeployment(_profileTarget.GameRoot, contextPath);
    }

    private static void RequireSameWriteTarget(Mo2ArchiveWriteTarget expectedTarget, Mo2ArchiveWriteTarget currentTarget)
    {
        bool sameOwner = currentTarget.ManagerKind == expectedTarget.ManagerKind
            && string.Equals(Path.GetFullPath(currentTarget.ModlistPath), Path.GetFullPath(expectedTarget.ModlistPath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(currentTarget.Provider, expectedTarget.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(currentTarget.ExpectedContextId, expectedTarget.ExpectedContextId, StringComparison.Ordinal)
            && string.Equals(currentTarget.ExpectedProfileId, expectedTarget.ExpectedProfileId, StringComparison.Ordinal);
        if (!sameOwner) throw new ArchiveOrderException("The active archive-order owner changed after the preview. Scan again before applying or undoing an order.");
        if (currentTarget.WriteBlockedReason is not null) throw new ArchiveOrderException(currentTarget.WriteBlockedReason);
    }

    private static Mo2ArchiveWriteTarget RefreshVortexWriteTarget(Mo2ArchiveWriteTarget expectedTarget)
    {
        if (expectedTarget.ContextPath is null) throw new ArchiveOrderException("The Vortex manager context is unavailable.");
        VortexManagerContext context = VortexManagerContextStore.Read(expectedTarget.ContextPath);
        Mo2ArchiveWriteTarget currentTarget = VortexArchiveWriteTargetResolver.Resolve(expectedTarget.ContextPath, context);
        bool sameOwner = currentTarget.ManagerKind == expectedTarget.ManagerKind
            && string.Equals(Path.GetFullPath(currentTarget.ModlistPath), Path.GetFullPath(expectedTarget.ModlistPath), StringComparison.OrdinalIgnoreCase)
            && string.Equals(currentTarget.Provider, expectedTarget.Provider, StringComparison.OrdinalIgnoreCase)
            && string.Equals(currentTarget.ExpectedProfileId, expectedTarget.ExpectedProfileId, StringComparison.Ordinal);
        if (!sameOwner) throw new ArchiveOrderException("The active archive-order owner changed during the Vortex write.");
        if (currentTarget.WriteBlockedReason is not null) throw new ArchiveOrderException(currentTarget.WriteBlockedReason);
        return currentTarget;
    }

    private static ArchiveOrderObservation Observe(Mo2ArchiveProfile profile, Mo2ArchiveWriteTarget target)
        => ManagedArchiveOrderObserver.Observe(profile, target, target.WriteBlockedReason is not null || profile.OrderEvidence?.IsRepairableLegacyOrder == true || profile.OrderEvidence?.UnlistedArchives.Length > 0);

    private void ClearUndo()
    {
        _savedOwners = null;
        _lastApply = null;
        _lastTargetPath = null;
        _lastWriter = null;
        CanUndo = false;
    }

    private void EnterOperation()
    {
        if (Interlocked.CompareExchange(ref _operationActive, 1, 0) != 0) throw new ArchiveOrderException("Another archive order operation is already in progress.");
    }

    private void ExitOperation() => Volatile.Write(ref _operationActive, 0);

    private static Mo2ArchiveProfile ScanManagedProfile(string mo2Root, string profileModlistPath) => Mo2ArchiveProfileScanner.ScanInstance(mo2Root, profileModlistPath, null, true);

    private static IArchiveOrderWriter CreateWriter(Mo2ArchiveWriteTarget? target)
    {
        if (target is { ManagerKind: ModManagerKind.Vortex, ContextPath: not null })
        {
            VortexManagerContext context = VortexManagerContextStore.Read(target.ContextPath);
            if (!string.Equals(context.ContextId, target.ExpectedContextId, StringComparison.Ordinal) || !string.Equals(context.ProfileId, target.ExpectedProfileId, StringComparison.Ordinal)) throw new ArchiveOrderException("The active Vortex profile or deployment changed after the scan. Scan again before applying.");
            VortexOrderBridgeStore store = new(Path.GetDirectoryName(target.ContextPath)!);
            return new VortexArchiveOrderWriter(context, request => store.Exchange(request, TimeSpan.FromSeconds(60)), () => DateTimeOffset.UtcNow);
        }
        return new ArchiveOrderWriter(() => DateTimeOffset.UtcNow);
    }
}
