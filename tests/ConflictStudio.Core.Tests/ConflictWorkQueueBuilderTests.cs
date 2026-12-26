using ConflictStudio.Core;

namespace ConflictStudio.Core.Tests;

[TestClass]
public sealed class ConflictWorkQueueBuilderTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PredictedPrecedenceIgnoresLineShiftsButExpiresChangedWinners(bool tweak)
    {
        ProfileScanReceipt BuildReceipt(string prefix, int value)
        {
            ModSourceInventory inventory = tweak
                ? new([], [], [new("Alpha", "r6\\tweaks\\a.yaml", prefix + "Items.Test.value: 1"), new("Beta", "r6\\tweaks\\z.yaml", "Items.Test.value: " + value)], [])
                : new([new("Alpha", "r6\\scripts\\a.reds", prefix + "@replaceMethod(Test)\nfunc Run() -> Int32 { return 1; }"), new("Beta", "r6\\scripts\\z.reds", "@replaceMethod(Test)\nfunc Run() -> Int32 { return " + value + "; }")], [], [], []);
            InteractionFinding[] findings = InteractionReportBuilder.Build(inventory);
            Assert.IsTrue(tweak ? findings.Single().TweakPrecedence!.Status == PrecedenceStatus.Predicted : findings.Single().RedScriptPrecedence!.Status == PrecedenceStatus.Predicted);
            return Receipt() with { InteractionFindings = findings, RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts), TweakOverlaps = TweakInteractionAnalyzer.Analyze(inventory.TweakSources) };
        }
        ConflictWorkItem Item(ProfileScanReceipt receipt) => ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        ProfileScanReceipt original = BuildReceipt("", 2);
        ConflictWorkItem first = Item(original);
        EvidenceDecision decision = Decision(original, first, first.EvidenceSha256, "Chosen override.");
        ProfileScanReceipt shifted = BuildReceipt("\n\n", 2);

        Assert.AreEqual(first.EvidenceSha256, Item(shifted).EvidenceSha256);
        Assert.AreEqual(ConflictWorkState.Reviewed, ConflictWorkQueueBuilder.Build(shifted, [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak).State);
        Assert.AreNotEqual(first.EvidenceSha256, Item(BuildReceipt("", 3)).EvidenceSha256);
    }

    [TestMethod]
    public void SourcePredictionsReachCardsComparisonsAndSerializedReports()
    {
        ModSourceInventory inventory = new([
            new("Alpha", "r6\\scripts\\a.reds", "@replaceMethod(PlayerPuppet)\npublic func Example() -> Void { let a: Int32 = 1; }"),
            new("Beta", "r6\\scripts\\z.reds", "@replaceMethod(PlayerPuppet)\npublic func Example() -> Void { let a: Int32 = 2; }")
        ], [], [new("Alpha", "r6\\tweaks\\z.yaml", "Items.Example.value: 1"), new("Beta", "r6\\tweaks\\^last.yaml", "Items.Example.value: 2")], []);
        InteractionFinding[] findings = InteractionReportBuilder.Build(inventory);
        ProfileScanReceipt receipt = Receipt() with
        {
            InteractionFindings = findings,
            RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts),
            TweakOverlaps = TweakInteractionAnalyzer.Analyze(inventory.TweakSources)
        };
        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(receipt, []).Where(value => value.Surface == ConflictSurface.ScriptAndTweak).ToArray();

        Assert.HasCount(2, items);
        foreach (ConflictWorkItem item in items)
        {
            StringAssert.Contains(item.Summary, "Predicted winning");
            StringAssert.Contains(item.Summary, "Beta:");
            StringAssert.Contains(item.Summary, "Alpha:");
            StringAssert.Contains(item.Comparisons.Single().Description, "Predicted winning");
        }
        ProfileScanReceipt restored = System.Text.Json.JsonSerializer.Deserialize<ProfileScanReceipt>(System.Text.Json.JsonSerializer.Serialize(receipt))!;
        Assert.AreEqual("Beta", restored.InteractionFindings.Single(value => value.TweakPrecedence is not null).TweakPrecedence!.Winner!.Provider);
        Assert.AreEqual("Beta", restored.InteractionFindings.Single(value => value.RedScriptPrecedence is not null).RedScriptPrecedence!.Winner!.Provider);
    }

    [TestMethod]
    [DataRow("TweakXL RED")]
    [DataRow("RedScript registration")]
    public void IncompleteSourcesSuppressPredictedWinners(string surface)
    {
        ModSourceInventory inventory = new([
            new("Alpha", "r6\\scripts\\a.reds", "@replaceMethod(PlayerPuppet)\npublic func Example() -> Void { let a: Int32 = 1; }"),
            new("Beta", "r6\\scripts\\z.reds", "@replaceMethod(PlayerPuppet)\npublic func Example() -> Void { let a: Int32 = 2; }")
        ], [], [new("Alpha", "r6\\tweaks\\a.yaml", "Items.Example.value: 1"), new("Beta", "r6\\tweaks\\z.yaml", "Items.Example.value: 2")], [new("Unknown", "missing", surface, "Unavailable source")]);
        InteractionFinding[] findings = InteractionReportBuilder.Build(inventory);
        if (surface.StartsWith("TweakXL", StringComparison.Ordinal))
        {
            PrecedenceResult<TweakOperation> result = findings.Single(value => value.TweakPrecedence is not null).TweakPrecedence!;
            Assert.AreEqual(PrecedenceStatus.Unresolved, result.Status);
            Assert.IsNull(result.Winner);
        }
        else
        {
            PrecedenceResult<RedScriptHook> result = findings.Single(value => value.RedScriptPrecedence is not null).RedScriptPrecedence!;
            Assert.AreEqual(PrecedenceStatus.Unresolved, result.Status);
            Assert.IsNull(result.Winner);
        }
    }

    [TestMethod]
    [DataRow("TweakXL RED")]
    [DataRow("RedScript registration")]
    [DataRow("CET Lua activation")]
    public void SourceCoverageLimitsRemainVisibleWithoutDemandingARepair(string surface)
    {
        ProfileScanReceipt receipt = Receipt() with { SourceFailures = [new("Example", "source", surface, "Source was not analyzed.")] };
        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "source");

        Assert.AreEqual(ConflictSurface.Diagnostic, item.Surface);
        Assert.AreEqual(EvidenceClassification.Informational, item.Classification);
        Assert.IsFalse(item.IsActionable);
        Assert.AreEqual("Source was not analyzed.", item.MeaningLabel);
        Assert.IsFalse(item.NextAction.Contains("Fix", StringComparison.Ordinal));
    }

    [TestMethod]
    public void BaseRelationshipsRemainEvidenceWithoutCreatingReviewCases()
    {
        ProfileScanReceipt BuildReceipt(string property, string prefix)
        {
            ModSourceInventory inventory = new([], [], [new("Base edit", "base.yaml", prefix + "Items.Base." + property + ": 2"), new("Clone", "clone.yaml", "Items.Child:\n  $base: Items.Base")], []);
            return Receipt() with { InteractionFindings = InteractionReportBuilder.Build(inventory), TweakOverlaps = TweakInteractionAnalyzer.Analyze(inventory.TweakSources) };
        }
        ProfileScanReceipt first = BuildReceipt("value", "");
        ProfileScanReceipt changed = BuildReceipt("other", "");
        Assert.IsFalse(ConflictWorkQueueBuilder.Build(first, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
        Assert.IsFalse(ConflictWorkQueueBuilder.Build(changed, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
        Assert.IsTrue(first.TweakOverlaps.Single().Operations.Any(value => value.Target == "Items.Base.value"));
        Assert.IsTrue(changed.TweakOverlaps.Single().Operations.Any(value => value.Target == "Items.Base.other"));
    }

    [TestMethod]
    [DataRow("array<\nBool >")]
    [DataRow("array<\tBool >")]
    [DataRow("array<Bool>")]
    public void FixRoundTwoFieldTypeFormattingPreservesReviewAndDisplay(string formattedType)
    {
        ProfileScanReceipt BuildReceipt(string type, int count)
        {
            string field = "@addField(PlayerPuppet)\nlet sharedState: " + type + ";";
            ModSourceInventory inventory = new([new("Alpha", "fields.reds", string.Join("\n", Enumerable.Repeat(field, count)))], [], [], []);
            return Receipt() with { InteractionFindings = InteractionReportBuilder.Build(inventory) };
        }
        ProfileScanReceipt originalReceipt = BuildReceipt("array< Bool >", 2);
        ProfileScanReceipt formattedReceipt = BuildReceipt(formattedType, 2);
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(originalReceipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        EvidenceDecision decision = Decision(originalReceipt, original, original.EvidenceSha256, "Array fields reviewed.");
        ConflictWorkItem formatted = ConflictWorkQueueBuilder.Build(formattedReceipt, [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        ConflictWorkItem changedType = ConflictWorkQueueBuilder.Build(BuildReceipt("array<Int32>", 2), [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        ConflictWorkItem changedCount = ConflictWorkQueueBuilder.Build(BuildReceipt(formattedType, 3), [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        Assert.AreEqual("array< Bool >", originalReceipt.InteractionFindings.Single().DeclarationEvidence![0].Type);
        Assert.AreEqual(formattedType, formattedReceipt.InteractionFindings.Single().DeclarationEvidence![0].Type);
        StringAssert.Contains(formatted.Summary, formattedType);
        Assert.AreEqual(original.EvidenceSha256, formatted.EvidenceSha256);
        Assert.AreEqual(ConflictWorkState.Reviewed, formatted.State);
        Assert.AreNotEqual(original.EvidenceSha256, changedType.EvidenceSha256);
        Assert.AreNotEqual(ConflictWorkState.Reviewed, changedType.State);
        Assert.AreNotEqual(original.EvidenceSha256, changedCount.EvidenceSha256);
        Assert.AreNotEqual(ConflictWorkState.Reviewed, changedCount.State);
    }

    [TestMethod]
    public void FixRoundInternalAddsPreserveExistingMixedLanguageRowIdentity()
    {
        string method = "@addMethod(PlayerPuppet)\npublic func Value() -> Bool { return true; }";
        ModSourceInventory inventory = new([new("Alpha", "one.reds", method + "\n" + method)],
            [new("Beta", "two.lua", "Override('PlayerPuppet', 'Value', function() return false end)")], [], []);
        ProfileScanReceipt current = Receipt() with
        {
            InteractionFindings = InteractionReportBuilder.Build(inventory),
            RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts),
            LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(inventory.LuaSources)
        };
        ProfileScanReceipt previous = current with
        {
            InteractionFindings = [new("PlayerPuppet.Value()", InteractionFindingKind.Review,
                "A CET override targets a RedScript method added by another active provider. This is a source overlap; the report does not establish a compiler or runtime outcome.", ["Beta", "Alpha"])]
        };
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(previous, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        EvidenceDecision decision = Decision(previous, original, original.EvidenceSha256, "Observed this profile.");
        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(current, [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        CollectionAssert.AreEqual(original.Providers, item.Providers);
        Assert.AreEqual(original.EvidenceSha256, item.EvidenceSha256);
        Assert.AreEqual(ConflictWorkState.Reviewed, item.State);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CetOccurrenceCountsRemainAvailableInSourceEvidence(bool crossProvider)
    {
        string registration = "Override('PlayerPuppet', 'Value', function(self, wrapped) return wrapped() end)";
        ProfileScanReceipt BuildReceipt(int count, string prefix)
        {
            LuaSource[] sources = [new("Alpha", "one.lua", prefix + string.Join("\n", Enumerable.Repeat(registration, count)))];
            if (crossProvider) sources = [.. sources, new("Beta", "two.lua", "Observe('PlayerPuppet', 'Value', function() end)")];
            ModSourceInventory inventory = new([], sources, [], []);
            return Receipt() with { InteractionFindings = InteractionReportBuilder.Build(inventory), LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(sources) };
        }
        ProfileScanReceipt originalReceipt = BuildReceipt(2, "");
        ProfileScanReceipt shifted = BuildReceipt(2, "\n\n");
        ProfileScanReceipt changed = BuildReceipt(3, "");
        Assert.AreEqual(2, originalReceipt.LuaCallbacks.Count(value => value.Kind == LuaCallbackEvidenceKind.Override));
        Assert.AreEqual(3, changed.LuaCallbacks.Count(value => value.Kind == LuaCallbackEvidenceKind.Override));
        CollectionAssert.AreEqual(originalReceipt.LuaCallbacks.Select(value => value.CallbackSha256).ToArray(), shifted.LuaCallbacks.Select(value => value.CallbackSha256).ToArray());
    }

    [TestMethod]
    public void MixedLanguageEvidenceRetainsSameLineRegistrationCounts()
    {
        string registration = "Override('PlayerPuppet', 'Value', function() return 1 end)";
        ProfileScanReceipt BuildReceipt(int count, string separator)
        {
            ModSourceInventory inventory = new([new("Beta", "two.reds", "@addMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 1; }")],
                [new("Alpha", "one.lua", string.Join(separator, Enumerable.Repeat(registration, count)))], [], []);
            return Receipt() with
            {
                InteractionFindings = InteractionReportBuilder.Build(inventory),
                RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts),
                LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(inventory.LuaSources)
            };
        }
        ProfileScanReceipt original = BuildReceipt(2, " ");
        ProfileScanReceipt shifted = BuildReceipt(2, "\n");
        ProfileScanReceipt changed = BuildReceipt(3, " ");

        Assert.HasCount(2, original.LuaCallbacks);
        Assert.HasCount(3, changed.LuaCallbacks);
        CollectionAssert.AreEqual(original.LuaCallbacks.Select(value => value.CallbackSha256).ToArray(), shifted.LuaCallbacks.Select(value => value.CallbackSha256).ToArray());
        Assert.IsFalse(ConflictWorkQueueBuilder.Build(changed, []).Any(value => value.IsCodeCase && value.IsActionable));
    }

    [TestMethod]
    [DataRow("Int32", 2)]
    [DataRow("Bool", 3)]
    public void FixRoundFieldTypeAndMultiplicityInvalidateReview(string changedType, int changedCount)
    {
        ProfileScanReceipt BuildReceipt(string type, int count, string prefix)
        {
            string field = "@addField(PlayerPuppet)\nlet sharedState: " + type + ";";
            ModSourceInventory inventory = new([new("Alpha", "fields.reds", prefix + string.Join("\n", Enumerable.Repeat(field, count)))], [], [], []);
            return Receipt() with { InteractionFindings = InteractionReportBuilder.Build(inventory) };
        }
        ProfileScanReceipt originalReceipt = BuildReceipt("Bool", 2, "");
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(originalReceipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        EvidenceDecision decision = Decision(originalReceipt, original, original.EvidenceSha256, "Fields reviewed.");
        ConflictWorkItem shifted = ConflictWorkQueueBuilder.Build(BuildReceipt("Bool", 2, "\n\n"), [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        ConflictWorkItem changed = ConflictWorkQueueBuilder.Build(BuildReceipt(changedType, changedCount, ""), [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        Assert.AreEqual(original.EvidenceSha256, shifted.EvidenceSha256);
        Assert.AreEqual(ConflictWorkState.Reviewed, shifted.State);
        Assert.AreNotEqual(original.EvidenceSha256, changed.EvidenceSha256);
        Assert.AreNotEqual(ConflictWorkState.Reviewed, changed.State);
        Assert.AreEqual(EvidenceClassification.CompilerEvidence, original.Classification);
        StringAssert.Contains(original.NextAction, "RedScript errors");
    }

    [TestMethod]
    [DataRow("replaceMethod", "return 2;", EvidenceClassification.Exclusive)]
    [DataRow("addMethod", "return 2;", EvidenceClassification.CompilerEvidence)]
    public void SameProviderMethodFindingsReachQueueWithDeclarationWording(string annotation, string secondBody, EvidenceClassification expected)
    {
        string text = "@" + annotation + "(PlayerPuppet)\npublic func Value() -> Int32 { return 1; }\n@" + annotation + "(PlayerPuppet)\npublic func Value() -> Int32 { " + secondBody + " }";
        ModSourceInventory inventory = new([new("Alpha", "one.reds", text)], [], [], []);
        InteractionFinding finding = InteractionReportBuilder.Build(inventory).Single();
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts) };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        Assert.AreEqual(expected, item.Classification);
        Assert.AreEqual("Alpha", item.Providers.Single());
        AssertSingleProviderWording(finding, item);
        if (expected == EvidenceClassification.Exclusive) StringAssert.Contains(item.NextAction, "replacement");
    }

    [TestMethod]
    [DataRow("Items.Test.value: 1\nItems.Test.value: 2")]
    [DataRow("Items.Test.tags: [Items.A]\nItems.Test.tags: [Items.B]")]
    [DataRow("Items.Test:\n  $base: Items.A\nItems.Test:\n  $base: Items.B")]
    public void SameFileDefinitionsRemainNonActionableContext(string text)
    {
        ModSourceInventory inventory = new([], [], [new("Alpha", "one.yaml", text)], []);
        TweakOverlap[] overlaps = TweakInteractionAnalyzer.Analyze(inventory.TweakSources);
        InteractionFinding finding = InteractionReportBuilder.Build(inventory).Single();
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = overlaps };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
        Assert.AreEqual("Alpha", finding.Providers.Single());
    }

    [TestMethod]
    public void ForwardingInternalOverridesRemainEvidenceWithoutCases()
    {
        string registration = "Override('PlayerPuppet', 'Value', function(self, wrapped) return wrapped() end)";
        ModSourceInventory inventory = new([], [new("Alpha", "one.lua", registration + "\n" + registration)], [], []);
        InteractionFinding finding = InteractionReportBuilder.Build(inventory).Single();
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(inventory.LuaSources) };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
        Assert.HasCount(2, receipt.LuaCallbacks);
    }

    private static void AssertSingleProviderWording(InteractionFinding finding, ConflictWorkItem item)
    {
        string prose = string.Join(" ", finding.Summary, item.Summary, item.NextAction, item.ClassificationLabel, item.ProofLabel, item.MeaningLabel, item.BoundaryLabel);
        foreach (string phrase in new[] { "mods", "either mod", "another provider", "Multiple providers", "active providers", "Both mods", "Two active tweak files" })
        {
            Assert.IsFalse(prose.Contains(phrase, StringComparison.OrdinalIgnoreCase), prose);
        }
    }

    [TestMethod]
    public void StoppingWrapperDoesNotMakeIdenticalReplacementsAConflict()
    {
        string replacement = "@replaceMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 1; }";
        string wrapper = "@wrapMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 0; }";
        ModSourceInventory inventory = new([new("Alpha", "one.reds", replacement + "\n" + replacement + "\n" + wrapper)], [], [], []);
        InteractionFinding finding = InteractionReportBuilder.Build(inventory).Single();
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts) };

        Assert.HasCount(3, receipt.RedScriptFlows);
        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
    }

    [TestMethod]
    public void SameProviderDuplicateFieldsReachQueueForCompilerEvidence()
    {
        string field = "@addField(PlayerPuppet)\nlet sharedState: Bool;";
        ModSourceInventory inventory = new([new("Alpha", "one.reds", field + "\n" + field)], [], [], []);
        InteractionFinding finding = InteractionReportBuilder.Build(inventory).Single();
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts) };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        Assert.AreEqual(EvidenceClassification.CompilerEvidence, item.Classification);
        Assert.AreEqual("PlayerPuppet.sharedState", item.Target);
        AssertSingleProviderWording(finding, item);
    }

    [TestMethod]
    public void SameProviderIntentionalChainsProduceNoQueueRows()
    {
        string wrapper = "@wrapMethod(PlayerPuppet)\npublic func Value() -> Int32 { return wrappedMethod(); }";
        string observer = "Observe('PlayerPuppet', 'Value', function() end)";
        ModSourceInventory inventory = new(
            [new("Alpha", "one.reds", wrapper + "\n" + wrapper)],
            [new("Alpha", "one.lua", observer + "\n" + observer)],
            [new("Alpha", "one.yaml", "Items.Test.tags: [!append Items.A, !append Items.B, !append-once Items.C, !append-once Items.C]")], []);
        ProfileScanReceipt receipt = Receipt() with
        {
            InteractionFindings = InteractionReportBuilder.Build(inventory),
            RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts),
            LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(inventory.LuaSources),
            TweakOverlaps = TweakInteractionAnalyzer.Analyze(inventory.TweakSources)
        };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
    }

    [TestMethod]
    public void BuildSeparatesAttentionFromSafeNoiseAndAppliesMatchingReview()
    {
        ProfileScanReceipt receipt = Receipt();
        ConflictWorkItem[] first = ConflictWorkQueueBuilder.Build(receipt, []);
        ConflictWorkItem overwrite = first.Single(value => value.Target == "base\\shared.mesh");
        EvidenceDecision decision = Decision(receipt, overwrite, overwrite.EvidenceSha256, "The patch intentionally wins.");

        ConflictWorkItem[] reviewed = ConflictWorkQueueBuilder.Build(receipt, [decision]);

        Assert.AreEqual(ConflictWorkState.Reviewed, reviewed.Single(value => value.Target == overwrite.Target).State);
        Assert.AreEqual(EvidenceClassification.Intentional, reviewed.Single(value => value.Target == overwrite.Target).Classification);
        Assert.AreEqual(ConflictWorkState.NoActionNeeded, reviewed.Single(value => value.Target == "r6\\scripts\\same.reds").State);
        Assert.AreEqual(ConflictWorkState.NeedsAttention, reviewed.Single(value => value.Target == "broken.archive").State);
    }

    [TestMethod]
    public void BuildExpiresReviewWhenEvidenceChanges()
    {
        ProfileScanReceipt receipt = Receipt();
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "base\\shared.mesh");
        EvidenceDecision decision = Decision(receipt, original, original.EvidenceSha256, "The patch intentionally wins.");
        ResourceConflict changed = receipt.ResourceConflicts[0] with { EngineWinnerArchive = "alpha.archive" };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt with { ResourceConflicts = [changed] }, [decision]).Single(value => value.Target == original.Target);

        Assert.AreEqual(ConflictWorkState.ReviewWhenRelevant, item.State);
        Assert.AreEqual(EvidenceClassification.EffectiveOverwrite, item.Classification);
    }

    [TestMethod]
    public void BuildDoesNotAllowAReviewToSuppressUnresolvedEvidence()
    {
        ProfileScanReceipt receipt = Receipt();
        ConflictWorkItem unresolved = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "broken.archive");
        EvidenceDecision decision = Decision(receipt, unresolved, unresolved.EvidenceSha256, "Ignore the unreadable archive.");

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, [decision]).Single(value => value.Target == unresolved.Target);

        Assert.AreEqual(ConflictWorkState.NeedsAttention, item.State);
        Assert.AreEqual(EvidenceClassification.Unresolved, item.Classification);
    }

    [TestMethod]
    public void BuildKeepsScriptReviewAcrossUnrelatedSourceContainerEdits()
    {
        ProfileScanReceipt receipt = Receipt() with
        {
            InteractionFindings = [new InteractionFinding("DamageSystem.ProcessHit()", InteractionFindingKind.Exclusive, "suppressed", ["Alpha", "Beta"])],
            RedScriptFlows = [new RedScriptFlowEvidence("Alpha", "alpha.reds", "DamageSystem.ProcessHit()", RedScriptFlowKind.Replace, RedScriptContinuationEvidence.NotApplicable, EvidenceConfidence.ExactToken, EvidenceImpact.Review, 1, new string('a', 64), new string('c', 64))]
        };
        receipt = receipt with { RedScriptFlows = [receipt.RedScriptFlows[0], receipt.RedScriptFlows[0] with { Provider = "Beta", FilePath = "beta.reds", BodySha256 = new string('d', 64) }] };
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "DamageSystem.ProcessHit()");
        EvidenceDecision decision = Decision(receipt, original, original.EvidenceSha256, "Alpha owns the method.");
        ProfileScanReceipt changed = receipt with { RedScriptFlows = [receipt.RedScriptFlows[0] with { SourceHash = new string('b', 64) }, receipt.RedScriptFlows[1]] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(changed, [decision]).Single(value => value.Target == original.Target);

        Assert.AreEqual(ConflictWorkState.Reviewed, item.State);
        Assert.AreEqual(EvidenceClassification.Intentional, item.Classification);
    }

    [TestMethod]
    public void BuildIncludesSharedStateAndUsesTheCurrentMatchingDecision()
    {
        SharedStateWriteFinding shared = SharedStateWriteAnalyzer.Analyze([], [new("Alpha", "a.lua", "TweakDB:SetFlat('Camera.limit', 1)"), new("Beta", "b.lua", "TweakDB:SetFlat('Camera.limit', 2)")]).Single();
        ProfileScanReceipt receipt = Receipt() with { SharedStateWrites = [shared] };
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.SharedState);
        EvidenceDecision expired = Decision(receipt, original, new string('a', 64), "Old review.");
        EvidenceDecision current = Decision(receipt, original, original.EvidenceSha256, "Current review.");

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, [expired, current]).Single(value => value.Surface == ConflictSurface.SharedState);

        Assert.AreEqual(ConflictWorkState.Reviewed, item.State);
        Assert.AreEqual("Current review.", item.ReviewRationale);
    }

    [TestMethod]
    public void BuildKeepsSharedStateReviewAcrossUnrelatedSourceContainerEdits()
    {
        SharedStateWriteFinding shared = SharedStateWriteAnalyzer.Analyze([], [new("Alpha", "a.lua", "TweakDB:SetFlat('Camera.limit', 1)"), new("Beta", "b.lua", "TweakDB:SetFlat('Camera.limit', 2)")]).Single();
        SharedStateWrite alpha = shared.Writes[0];
        SharedStateWrite beta = shared.Writes[1];
        ProfileScanReceipt receipt = Receipt() with { SharedStateWrites = [shared] };
        ConflictWorkItem original = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.SharedState);
        EvidenceDecision decision = Decision(receipt, original, original.EvidenceSha256, "Reviewed state write.");
        ProfileScanReceipt changed = receipt with { SharedStateWrites = [receipt.SharedStateWrites[0] with { Writes = [alpha with { SourceHash = new string('c', 64) }, beta] }] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(changed, [decision]).Single(value => value.Surface == ConflictSurface.SharedState);

        Assert.AreEqual(ConflictWorkState.Reviewed, item.State);
        Assert.AreEqual(EvidenceClassification.Intentional, item.Classification);
    }

    [TestMethod]
    public void ForwardingPathsAloneDoNotBecomeUserCases()
    {
        InteractionFinding finding = new("CraftingMainLogicController.OnUninitialize()", InteractionFindingKind.Review, "wrappers", ["Upgrade Weapons Unlocked", "Crafting Recipe Owned Labels"]);
        RedScriptFlowEvidence first = new("Upgrade Weapons Unlocked", "upgrade.reds", finding.Target, RedScriptFlowKind.Wrap, RedScriptContinuationEvidence.Continues, EvidenceConfidence.ExactToken, EvidenceImpact.None, 10, new string('a', 64));
        RedScriptFlowEvidence second = new("Crafting Recipe Owned Labels", "crafting.reds", finding.Target, RedScriptFlowKind.Wrap, RedScriptContinuationEvidence.Continues, EvidenceConfidence.ExactToken, EvidenceImpact.None, 20, new string('b', 64));
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], RedScriptFlows = [first, second] };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Target == finding.Target));
        Assert.HasCount(2, receipt.RedScriptFlows);
    }

    [TestMethod]
    public void NonForwardingCetOverrideOfAnAddedMethodRemainsSourceEvidence()
    {
        ModSourceInventory inventory = new([new("Alpha", "method.reds", "@addMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 1; }")],
            [new("Beta", "init.lua", "Override('PlayerPuppet', 'Value', function(self, wrapped) return 2 end)")], [], []);
        ProfileScanReceipt receipt = Receipt() with
        {
            InteractionFindings = InteractionReportBuilder.Build(inventory),
            RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts),
            LuaCallbacks = LuaCallbackEvidenceAnalyzer.Analyze(inventory.LuaSources)
        };

        Assert.HasCount(2, receipt.InteractionFindings.Single().Providers);
        Assert.AreEqual(LuaContinuationEvidence.Missing, receipt.LuaCallbacks.Single().Continuation);
        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Surface == ConflictSurface.ScriptAndTweak));
    }

    [TestMethod]
    public void LegacyWrapperReviewDoesNotBecomeAnAutomaticCase()
    {
        InteractionFinding finding = new("DamageSystem.ProcessHit()", InteractionFindingKind.Review, "wrapper can suppress", ["Alpha", "Beta"]);
        RedScriptFlowEvidence first = new("Alpha", "alpha.reds", finding.Target, RedScriptFlowKind.Wrap, RedScriptContinuationEvidence.EarlyReturnBeforeContinuation, EvidenceConfidence.ExactToken, EvidenceImpact.Review, 10, new string('a', 64));
        RedScriptFlowEvidence second = new("Beta", "beta.reds", finding.Target, RedScriptFlowKind.Wrap, RedScriptContinuationEvidence.Continues, EvidenceConfidence.ExactToken, EvidenceImpact.None, 20, new string('b', 64));
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], RedScriptFlows = [first, second] };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Target == finding.Target));
    }

    [TestMethod]
    public void BuildLabelsCompetingTweakValuesAsOrderSensitive()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Items.Pistol.damage", "10", false);
        TweakOperation beta = new("Beta", "beta.yaml", "Items.Pistol.damage", "20", false);
        InteractionFinding finding = new("Items.Pistol.damage", InteractionFindingKind.Review, "values differ", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [new TweakOverlap(finding.Target, TweakOverlapKind.ScalarOverwrite, [alpha, beta])] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == finding.Target);

        Assert.AreEqual(EvidenceClassification.CompetingDeclaration, item.Classification);
        Assert.AreEqual(ConflictCaseKind.CompetingDeclaration, item.CaseKind);
        Assert.AreEqual("Review: different values assigned", item.ClassificationLabel);
        Assert.AreEqual("The files set the same game value differently", item.ProofLabel);
        StringAssert.Contains(item.Summary, "10");
        StringAssert.Contains(item.Summary, "20");
    }

    [TestMethod]
    public void OpposingMembershipDoesNotBecomeCompatibleBecauseOrderIsKnown()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Vendors.Test.itemStock", "Items.StockA", true, TweakOperationKind.ArrayAppend);
        TweakOperation beta = new("Beta", "beta.yaml", "Vendors.Test.itemStock", "Items.StockA", true, TweakOperationKind.ArrayRemove);
        TweakOverlap overlap = new(alpha.Target, TweakOverlapKind.OpposingMutation, [alpha, beta]);
        InteractionFinding finding = new(alpha.Target, InteractionFindingKind.Review, "opposing membership", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [overlap] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == finding.Target);

        Assert.AreEqual(EvidenceClassification.CompetingDeclaration, item.Classification);
        Assert.IsTrue(item.IsActionable);
        StringAssert.Contains(item.Summary, "Items.StockA");
        StringAssert.Contains(item.Summary, "adds");
        StringAssert.Contains(item.Summary, "removes");
        StringAssert.Contains(item.MeaningLabel, "list");
        Assert.IsFalse(item.BoundaryLabel.Contains("different source values", StringComparison.Ordinal));
    }

    [TestMethod]
    public void BuildKeepsDistinctVendorAppendsOutOfTheActionableQueue()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Vendors.Test.itemStock", "Items.StockA", true, TweakOperationKind.ArrayAppend);
        TweakOperation beta = new("Beta", "beta.yaml", "Vendors.Test.itemStock", "Items.StockB", true, TweakOperationKind.ArrayAppend);
        TweakOverlap overlap = new(alpha.Target, TweakOverlapKind.ComposableMutation, [alpha, beta]);
        InteractionFinding finding = new(alpha.Target, InteractionFindingKind.Composable, "compose", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [overlap] };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Target == finding.Target));
        Assert.HasCount(2, receipt.TweakOverlaps.Single().Operations);
    }

    [TestMethod]
    public void BuildExplainsDistinctAddAndRemoveAsCompatibleArrayChanges()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Items.Test.tags", "Items.A", true, TweakOperationKind.ArrayAppend);
        TweakOperation beta = new("Beta", "beta.yaml", "Items.Test.tags", "Items.B", true, TweakOperationKind.ArrayRemove);
        TweakOverlap overlap = new(alpha.Target, TweakOverlapKind.ComposableMutation, [alpha, beta]);
        InteractionFinding finding = new(alpha.Target, InteractionFindingKind.Composable, "compose", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [overlap] };

        Assert.IsFalse(ConflictWorkQueueBuilder.Build(receipt, []).Any(value => value.Target == finding.Target));
        Assert.HasCount(2, receipt.TweakOverlaps.Single().Operations);
    }

    [TestMethod]
    public void BuildDoesNotClaimLastWinsForCompetingRecordConstruction()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Items.NewRecord.$base", "Items.TemplateA", false, TweakOperationKind.BaseDeclaration);
        TweakOperation beta = new("Beta", "beta.yaml", "Items.NewRecord.$base", "Items.TemplateB", false, TweakOperationKind.BaseDeclaration);
        TweakOverlap overlap = new(alpha.Target, TweakOverlapKind.RecordDefinitionCollision, [alpha, beta]);
        InteractionFinding finding = new(alpha.Target, InteractionFindingKind.Review, "definition", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [overlap] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == finding.Target);

        Assert.AreEqual(EvidenceClassification.Review, item.Classification);
        Assert.AreEqual("Review: different definitions for one game entry", item.ClassificationLabel);
        Assert.AreEqual("Several mods define the same game entry differently", item.ProofLabel);
        StringAssert.Contains(item.NextAction, "compatibility patch");
    }

    [TestMethod]
    public void BuildKeepsUnknownSourceArrayContentsAsOneReviewCase()
    {
        TweakOperation alpha = new("Alpha", "alpha.yaml", "Items.Test.tags", "Items.Source.tags", true, TweakOperationKind.ArrayAppendFrom);
        TweakOperation beta = new("Beta", "beta.yaml", "Items.Test.tags", "Items.A", true, TweakOperationKind.ArrayRemove);
        TweakOverlap overlap = new(alpha.Target, TweakOverlapKind.SourceArrayDependency, [alpha, beta]);
        InteractionFinding finding = new(alpha.Target, InteractionFindingKind.Review, "source", ["Alpha", "Beta"]);
        ProfileScanReceipt receipt = Receipt() with { InteractionFindings = [finding], TweakOverlaps = [overlap] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == finding.Target);

        Assert.AreEqual(EvidenceClassification.Review, item.Classification);
        Assert.AreEqual("Review: a copied list may change", item.ClassificationLabel);
        Assert.AreEqual("One mod copies a list that another mod changes", item.ProofLabel);
    }

    [TestMethod]
    public void BuildGroupsLooseFilesOnlyWhenTheReviewCoversTheNamedGroup()
    {
        VirtualFileProvider alphaOne = new("Alpha", "a1", 1, new string('a', 64), 0, 10);
        VirtualFileProvider betaOne = new("Beta", "b1", 1, new string('b', 64), 1, 9);
        VirtualFileProvider alphaTwo = alphaOne with { PhysicalPath = "a2", Sha256 = new string('c', 64) };
        VirtualFileProvider betaTwo = betaOne with { PhysicalPath = "b2", Sha256 = new string('d', 64) };
        ProfileScanReceipt receipt = Receipt() with { VirtualFileShadows = [new VirtualFileShadow("r6\\scripts\\one.reds", "Alpha", VirtualFileRelation.Different, [alphaOne, betaOne]), new VirtualFileShadow("r6\\scripts\\two.reds", "Alpha", VirtualFileRelation.Different, [alphaTwo, betaTwo])] };

        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(receipt, []).Where(value => value.Surface == ConflictSurface.VirtualFile).ToArray();
        ConflictWorkItem group = items.Single();
        EvidenceDecision decision = Decision(receipt, group, group.EvidenceSha256, "Alpha intentionally wins these two named paths.");
        ConflictWorkItem[] reviewed = ConflictWorkQueueBuilder.Build(receipt, [decision]).Where(value => value.Surface == ConflictSurface.VirtualFile).ToArray();
        string[] expectedPaths = ["r6\\scripts\\one.reds", "r6\\scripts\\two.reds"];

        Assert.AreEqual(1, items.Length);
        CollectionAssert.AreEquivalent(expectedPaths, group.RelatedTargets);
        Assert.AreEqual(ConflictWorkState.Reviewed, reviewed.Single().State);
    }

    [TestMethod]
    public void BuildCollapsesASharedArchiveOrderFailureIntoOneAction()
    {
        ResourceProvider alpha = new("alpha.archive", 7, "base\\one.mesh", new string('a', 40), ProviderName: "Alpha");
        ResourceProvider beta = new("beta.archive", 7, "base\\one.mesh", new string('b', 40), ProviderName: "Beta");
        ResourceConflict first = new(7, "base\\one.mesh", ResourceConflictKind.Unresolved, "unresolved", [alpha, beta]);
        ResourceConflict second = first with { ResourceHash = 8, DisplayName = "base\\two.mesh" };
        ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.Unresolved, "Settings", "modlist.txt", "Beta.archive is missing from the active archive order.") { MissingEntries = ["Beta.archive"] };
        ProfileScanReceipt receipt = Receipt() with { ArchiveFailures = [], ResourceConflicts = [first, second], ArchiveOrderEvidence = evidence };

        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(receipt, []);

        ConflictWorkItem diagnostic = items.Single(value => value.Surface == ConflictSurface.Diagnostic && value.Target == "Archive load order");
        Assert.AreEqual(ConflictWorkState.NeedsAttention, diagnostic.State);
        Assert.IsTrue(diagnostic.Summary.Contains("2 packed resources", StringComparison.Ordinal));
        Assert.IsFalse(items.Any(value => value.Surface == ConflictSurface.PackedResource));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BuildOffersInactiveArchiveMaintenanceOnlyWhenTheEntriesWillBeRemoved(bool preserveInactiveArchives)
    {
        ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.ManagedModlist, "Settings", "modlist.txt", "One inactive archive entry was ignored.") { IgnoredEntries = ["Inactive.archive"], PreserveInactiveArchives = preserveInactiveArchives };
        ProfileScanReceipt receipt = Receipt() with { ArchiveFailures = [], ArchiveOrderEvidence = evidence };

        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(receipt, []).Where(value => value.Target == "Archive order maintenance").ToArray();

        Assert.HasCount(preserveInactiveArchives ? 0 : 1, items);
        if (!preserveInactiveArchives)
        {
            Assert.AreEqual(ConflictWorkState.ReviewWhenRelevant, items[0].State);
            Assert.IsTrue(items[0].NextAction.Contains("Load order", StringComparison.OrdinalIgnoreCase));
        }
        Assert.HasCount(1, receipt.ArchiveOrderEvidence!.IgnoredEntries);
    }

    [TestMethod]
    public void BuildKeepsParserCoverageFailuresOutOfTheConflictQueue()
    {
        ProfileScanReceipt receipt = Receipt() with
        {
            ArchiveXlFailures = [new ArchiveXlSourceFailure("Alpha", "alpha.xl", "A future ArchiveXL operation is not covered.", ArchiveXlFailureKind.Coverage)],
            SourceFailures = [new SourceAnalysisFailure("Beta", "beta.yaml", "TweakXL", "TweakXL source could not be represented completely: Unsupported shape")]
        };

        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(receipt, []);

        Assert.IsFalse(items.Any(value => value.Target is "alpha.xl" or "beta.yaml"));
    }

    [TestMethod]
    public void BuildKeepsMalformedArchiveXlFailuresVisibleRegardlessOfMessagePrefix()
    {
        ProfileScanReceipt receipt = Receipt() with { ArchiveXlFailures = [new ArchiveXlSourceFailure("Alpha", "alpha.xl", "ArchiveXL source could not be represented completely: invalid mapping", ArchiveXlFailureKind.Malformed)] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "alpha.xl");

        Assert.AreEqual(ConflictSurface.Diagnostic, item.Surface);
        Assert.AreEqual(ConflictWorkState.NeedsAttention, item.State);
    }

    [TestMethod]
    public void BuildKeepsOperationalSourceFailuresVisible()
    {
        ProfileScanReceipt receipt = Receipt() with { SourceFailures = [new SourceAnalysisFailure("Beta", "Beta", "MO2 path", "Active mod directory missing")] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "Beta");

        Assert.AreEqual(ConflictSurface.Diagnostic, item.Surface);
        Assert.AreEqual(ConflictWorkState.NeedsAttention, item.State);
    }

    [TestMethod]
    public void BuildDescribesAnInvalidRedmodAsASetupProblemInsteadOfUnknownConflictEvidence()
    {
        SourceAnalysisFailure failure = new("Broken REDmod", "mods\\Broken\\info.json", "REDmod", "This folder will not load as a REDmod because its required info.json descriptor is missing.");
        ProfileScanReceipt receipt = Receipt() with { SourceFailures = [failure] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == failure.FilePath);

        Assert.AreEqual("REDmod not loaded", item.ClassificationLabel);
        Assert.AreEqual("Required descriptor is missing or invalid", item.ProofLabel);
        StringAssert.Contains(item.NextAction, "Reinstall or repair");
    }

    [TestMethod]
    public void BuildKeepsOperationalArchiveXlFailuresVisible()
    {
        ProfileScanReceipt receipt = Receipt() with { ArchiveXlFailures = [new ArchiveXlSourceFailure("Alpha", "missing-root", "The ArchiveXL provider root does not exist.")] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "missing-root");

        Assert.AreEqual(ConflictSurface.Diagnostic, item.Surface);
        Assert.AreEqual(ConflictWorkState.NeedsAttention, item.State);
    }

    [TestMethod]
    public void BuildRoutesARedmodOrderFailureToRedmodDeployment()
    {
        ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.Unresolved, "Overwrite", "MO_REDmod_load_order.txt", "The REDmod order is stale.") { SourcePaths = ["MO_REDmod_load_order.txt"], MissingEntries = ["RedmodA"], ProblemLane = ArchiveOrderProblemLane.Redmod };
        ProfileScanReceipt receipt = Receipt() with { ArchiveFailures = [], ArchiveOrderEvidence = evidence };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "Archive load order");

        Assert.IsTrue(item.NextAction.Contains("Re-deploy REDmods", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(item.NextAction.Contains("add every named active archive", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void BuildKeepsCompleteCombinedVortexOrderOnTheRepairPath()
    {
        ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.Unresolved, "Vortex", null, "A legacy order entry is missing.") { ProblemLane = ArchiveOrderProblemLane.Combined };
        ProfileScanReceipt receipt = Receipt() with { ArchiveFailures = [], ArchiveOrderEvidence = evidence, ManagerKind = ModManagerKind.Vortex };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "Archive load order");

        Assert.AreEqual("A legacy order entry is missing. For REDmods, deploy the active Vortex profile, then re-check conflicts.", item.NextAction);
        Assert.IsTrue(item.Summary.Contains("two order problems", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(ArchiveOrderProblemLane.Legacy)]
    [DataRow(ArchiveOrderProblemLane.Redmod)]
    [DataRow(ArchiveOrderProblemLane.Combined)]
    public void BuildRoutesIncompleteVortexArchivesToScanInputRepair(ArchiveOrderProblemLane lane)
    {
        ArchiveOrderEvidence evidence = new(ArchiveOrderEvidenceKind.Unresolved, "Vortex", null, "An active archive could not be read.")
        {
            ProblemLane = lane,
            IncompleteArchiveLane = lane
        };
        ProfileScanReceipt receipt = Receipt() with { ArchiveFailures = [], ArchiveOrderEvidence = evidence, ManagerKind = ModManagerKind.Vortex };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Target == "Archive load order");

        Assert.AreEqual("Fix the named unreadable or missing archive input, then rescan.", item.NextAction);
        Assert.IsTrue(item.Summary.Contains("incomplete archive scan input", StringComparison.Ordinal));
        Assert.IsFalse(item.NextAction.Contains("order", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void WorkItemsExposeReadableLabelsForTheDesktop()
    {
        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(Receipt(), []).Single(value => value.Target == "base\\shared.mesh");

        Assert.AreEqual("Review when relevant", item.StateLabel);
        Assert.AreEqual("Packed archive file", item.SurfaceLabel);
        Assert.AreEqual("One installed copy takes priority", item.ClassificationLabel);
    }

    [TestMethod]
    public void VortexFileOverrideUsesManagerSpecificActionLanguage()
    {
        VirtualFileProvider winner = new("Beta", "ignored", 4, new string('b', 64), 0);
        VirtualFileProvider loser = new("Alpha", "ignored", 4, new string('a', 64), 1);
        ProfileScanReceipt receipt = Receipt() with { ManagerKind = ModManagerKind.Vortex, VirtualFileShadows = [new VirtualFileShadow("r6\\scripts\\shared.reds", "Beta", VirtualFileRelation.Different, [winner, loser])] };

        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.VirtualFile);

        Assert.AreEqual("The current mod order selects one copy of this file", item.ProofLabel);
        StringAssert.Contains(item.Summary, "Vortex");
        StringAssert.Contains(item.NextAction, "Vortex");
        Assert.IsFalse(item.NextAction.Contains("MO2", StringComparison.Ordinal));
    }

    [TestMethod]
    public void InteractionDecisionHashIgnoresPresentationCopyButChangesWithEvidence()
    {
        string target = "DamageSystem.ProcessHit()";
        ProfileScanReceipt first = ReplacementReceipt();
        ProfileScanReceipt rewritten = first with { InteractionFindings = [first.InteractionFindings[0] with { Summary = "Better wording" }] };
        ProfileScanReceipt changed = first with { RedScriptFlows = [first.RedScriptFlows[0] with { BodySha256 = new string('d', 64) }, first.RedScriptFlows[1]] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string rewrittenHash = ConflictWorkQueueBuilder.Build(rewritten, []).Single(value => value.Target == target).EvidenceSha256;
        Assert.AreEqual(originalHash, rewrittenHash);
        Assert.AreNotEqual(originalHash, ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256);
    }

    [TestMethod]
    public void InteractionDecisionHashIgnoresLineShiftsButChangesWithReplacementBody()
    {
        string target = "DamageSystem.ProcessHit()";
        ProfileScanReceipt first = ReplacementReceipt();
        RedScriptFlowEvidence flow = first.RedScriptFlows[0];
        ProfileScanReceipt shifted = first with { RedScriptFlows = [flow with { Line = 25, SourceHash = new string('b', 64) }, first.RedScriptFlows[1]] };
        ProfileScanReceipt changed = first with { RedScriptFlows = [flow with { BodySha256 = new string('d', 64) }, first.RedScriptFlows[1]] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string shiftedHash = ConflictWorkQueueBuilder.Build(shifted, []).Single(value => value.Target == target).EvidenceSha256;
        Assert.AreEqual(originalHash, shiftedHash);
        Assert.AreNotEqual(originalHash, ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256);
    }

    [TestMethod]
    public void InteractionDecisionHashUsesTargetScopedRedScriptBodyEvidence()
    {
        string target = "DamageSystem.ProcessHit()";
        ProfileScanReceipt first = ReplacementReceipt();
        RedScriptFlowEvidence flow = first.RedScriptFlows[0];
        ProfileScanReceipt relocated = first with { RedScriptFlows = [flow with { FilePath = @"D:\new\mods\Alpha\alpha.reds", Line = 30, SourceHash = new string('b', 64) }, first.RedScriptFlows[1]] };
        ProfileScanReceipt changed = first with { RedScriptFlows = [flow with { BodySha256 = new string('d', 64) }, first.RedScriptFlows[1]] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string relocatedHash = ConflictWorkQueueBuilder.Build(relocated, []).Single(value => value.Target == target).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256;

        Assert.AreEqual(originalHash, relocatedHash);
        Assert.AreNotEqual(originalHash, changedHash);
    }

    [TestMethod]
    public void InteractionDecisionHashUsesTargetScopedLuaCallbackEvidence()
    {
        string target = "DamageSystem.ProcessHit()";
        LuaCallbackEvidence callback = new(LuaCallbackEvidenceKind.Override, "DamageSystem.ProcessHit", EvidenceConfidence.Literal, EvidenceImpact.Review, LuaContinuationEvidence.Continues, 10, new string('a', 64), [new LuaSourceCopy("Alpha", @"C:\old\mods\Alpha\alpha.lua")], new string('c', 64));
        ProfileScanReceipt first = ReplacementReceipt() with { LuaCallbacks = [callback] };
        ProfileScanReceipt relocated = first with { LuaCallbacks = [callback with { Line = 30, SourceHash = new string('b', 64), Copies = [new LuaSourceCopy("Alpha", @"D:\new\mods\Alpha\alpha.lua")] }] };
        ProfileScanReceipt changed = first with { LuaCallbacks = [callback with { CallbackSha256 = new string('d', 64) }] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string relocatedHash = ConflictWorkQueueBuilder.Build(relocated, []).Single(value => value.Target == target).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256;

        Assert.AreEqual(originalHash, relocatedHash);
        Assert.AreNotEqual(originalHash, changedHash);
    }

    [TestMethod]
    public void LuaInteractionDecisionHashIgnoresVendoredGroupingChangesFromUnrelatedEdits()
    {
        string target = "DamageSystem.ProcessHit()";
        string registration = "Override('DamageSystem', 'ProcessHit', function(self, wrapped) self.Record(); return wrapped() end)";
        LuaSource alpha = new("Alpha", "alpha.lua", registration);
        LuaSource beta = new("Beta", "beta.lua", registration);
        LuaCallbackEvidence[] grouped = LuaCallbackEvidenceAnalyzer.Analyze([alpha, beta]);
        LuaCallbackEvidence[] splitByUnrelatedEdit = LuaCallbackEvidenceAnalyzer.Analyze([alpha with { Text = registration + "\nlocal unrelated = true" }, beta]);
        ProfileScanReceipt first = ReplacementReceipt() with { LuaCallbacks = grouped };
        ProfileScanReceipt changed = first with { LuaCallbacks = splitByUnrelatedEdit };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256;

        Assert.AreEqual(originalHash, changedHash);
    }

    [TestMethod]
    public void LegacyInteractionEvidenceFallsBackToWholeSourceHash()
    {
        string target = "DamageSystem.ProcessHit()";
        ProfileScanReceipt first = ReplacementReceipt();
        RedScriptFlowEvidence flow = first.RedScriptFlows[0] with { BodySha256 = null };
        first = first with { RedScriptFlows = [flow, first.RedScriptFlows[1]] };
        ProfileScanReceipt changed = first with { RedScriptFlows = [flow with { SourceHash = new string('b', 64) }, first.RedScriptFlows[1]] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Target == target).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Target == target).EvidenceSha256;

        Assert.AreNotEqual(originalHash, changedHash);
    }

    private static ProfileScanReceipt ReplacementReceipt()
    {
        ModSourceInventory inventory = new([
            new("Alpha", "alpha.reds", "@replaceMethod(DamageSystem)\npublic func ProcessHit() -> Void { First(); }"),
            new("Beta", "beta.reds", "@replaceMethod(DamageSystem)\npublic func ProcessHit() -> Void { Second(); }")], [], [], []);
        return Receipt() with { InteractionFindings = InteractionReportBuilder.Build(inventory), RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts) };
    }

    [TestMethod]
    public void LooseFileDecisionHashIgnoresAbsoluteProfilePositionButChangesWithPayload()
    {
        VirtualFileProvider alpha = new("Alpha", "a", 1, new string('a', 64), 10, 20);
        VirtualFileProvider beta = new("Beta", "b", 1, new string('b', 64), 11, 19);
        ProfileScanReceipt first = Receipt() with { VirtualFileShadows = [new VirtualFileShadow("r6\\scripts\\shared.reds", "Alpha", VirtualFileRelation.Different, [alpha, beta])] };
        ProfileScanReceipt shifted = first with { VirtualFileShadows = [first.VirtualFileShadows[0] with { Providers = [alpha with { ProfilePosition = 30 }, beta with { ProfilePosition = 31 }] }] };
        ProfileScanReceipt changed = first with { VirtualFileShadows = [first.VirtualFileShadows[0] with { Providers = [alpha with { Sha256 = new string('c', 64) }, beta] }] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Surface == ConflictSurface.VirtualFile).EvidenceSha256;
        string shiftedHash = ConflictWorkQueueBuilder.Build(shifted, []).Single(value => value.Surface == ConflictSurface.VirtualFile).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Surface == ConflictSurface.VirtualFile).EvidenceSha256;

        Assert.AreEqual(originalHash, shiftedHash);
        Assert.AreNotEqual(originalHash, changedHash);
    }

    [TestMethod]
    public void SharedStateDecisionHashChangesWithOperationButNotLineOrSourceHash()
    {
        SharedStateWriteFinding shared = SharedStateWriteAnalyzer.Analyze([], [new("Alpha", "a.lua", "TweakDB:SetFlat('Camera.limit', 1)"), new("Beta", "b.lua", "TweakDB:SetFlat('Camera.limit', 2)")]).Single();
        SharedStateWrite alpha = shared.Writes[0];
        SharedStateWrite beta = shared.Writes[1];
        ProfileScanReceipt first = Receipt() with { SharedStateWrites = [shared] };
        ProfileScanReceipt shifted = first with { SharedStateWrites = [first.SharedStateWrites[0] with { Writes = [alpha with { Line = 20, SourceHash = new string('c', 64) }, beta] }] };
        ProfileScanReceipt changed = first with { SharedStateWrites = [first.SharedStateWrites[0] with { Writes = [alpha with { Operation = "SetInt" }, beta] }] };

        string originalHash = ConflictWorkQueueBuilder.Build(first, []).Single(value => value.Surface == ConflictSurface.SharedState).EvidenceSha256;
        string shiftedHash = ConflictWorkQueueBuilder.Build(shifted, []).Single(value => value.Surface == ConflictSurface.SharedState).EvidenceSha256;
        string changedHash = ConflictWorkQueueBuilder.Build(changed, []).Single(value => value.Surface == ConflictSurface.SharedState).EvidenceSha256;

        Assert.AreEqual(originalHash, shiftedHash);
        Assert.AreNotEqual(originalHash, changedHash);
    }

    [TestMethod]
    public void FileColumnDistinguishesMatchingNamesAndPreservesReviewedEvidence()
    {
        ModSourceInventory inventory = new([
            new("Alpha", "r6/scripts/alpha/combat.reds", "@replaceMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 1; }"),
            new("Beta", "r6/scripts/beta/combat.reds", "@replaceMethod(PlayerPuppet)\npublic func Value() -> Int32 { return 2; }")
        ], [], [], []);
        ProfileScanReceipt receipt = Receipt() with
        {
            InteractionFindings = InteractionReportBuilder.Build(inventory),
            RedScriptFlows = RedScriptFlowEvidenceAnalyzer.Analyze(inventory.RedScripts)
        };
        ConflictWorkItem item = ConflictWorkQueueBuilder.Build(receipt, []).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);
        EvidenceDecision decision = Decision(receipt, item, item.EvidenceSha256, "Chosen replacement.");
        ConflictWorkItem reviewed = ConflictWorkQueueBuilder.Build(receipt, [decision]).Single(value => value.Surface == ConflictSurface.ScriptAndTweak);

        Assert.AreEqual("combat.reds", item.FilesSummary);
        Assert.AreEqual("Alpha: r6\\scripts\\alpha\\combat.reds" + Environment.NewLine + "Beta: r6\\scripts\\beta\\combat.reds", item.FilesDetails);
        Assert.AreEqual(item.FilesDetails, reviewed.FilesDetails);
        Assert.AreEqual(item.EvidenceSha256, reviewed.EvidenceSha256);
        Assert.AreEqual(ConflictWorkState.Reviewed, reviewed.State);
        string serialized = System.Text.Json.JsonSerializer.Serialize(item);
        Assert.IsFalse(serialized.Contains("FilesSummary", StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains("FilesDetails", StringComparison.Ordinal));
    }

    [TestMethod]
    public void FileColumnShowsRuntimeSourcesAndLeavesMissingEvidenceExplicit()
    {
        SharedStateWriteFinding shared = SharedStateWriteAnalyzer.Analyze([], [new("Alpha", "a.lua", "TweakDB:SetFlat('Camera.limit', 1)"), new("Beta", "b.lua", "TweakDB:SetFlat('Camera.limit', 2)")]).Single();
        ConflictWorkItem[] items = ConflictWorkQueueBuilder.Build(Receipt() with { SharedStateWrites = [shared] }, []);
        ConflictWorkItem item = items.Single(value => value.Surface == ConflictSurface.SharedState);

        Assert.AreEqual("a.lua, b.lua", item.FilesSummary);
        StringAssert.Contains(item.FilesDetails, "Alpha: a.lua");
        StringAssert.Contains(item.FilesDetails, "Beta: b.lua");
        Assert.AreEqual("Not recorded", items.Single(value => value.Surface == ConflictSurface.Diagnostic).FilesSummary);
        Assert.AreEqual("same.reds", items.Single(value => value.Surface == ConflictSurface.VirtualFile).FilesSummary);
    }

    private static ProfileScanReceipt Receipt()
    {
        ResourceProvider alpha = new("alpha.archive", 7, "base\\shared.mesh", new string('a', 40), ProviderName: "Alpha");
        ResourceProvider beta = new("beta.archive", 7, "base\\shared.mesh", new string('b', 40), ProviderName: "Beta");
        VirtualFileProvider first = new("Alpha", "ignored", 4, new string('c', 64), 0);
        VirtualFileProvider second = new("Beta", "ignored", 4, new string('c', 64), 1);
        return new ProfileScanReceipt(1, "Standard", DateTimeOffset.UtcNow, ["Alpha", "Beta"], ["beta.archive", "alpha.archive"], [new RdarArchiveFailure("Broken", "broken.archive", "Unreadable archive")], [new ResourceConflict(7, "base\\shared.mesh", ResourceConflictKind.Divergent, "beta.archive", [beta, alpha])], [new VirtualFileShadow("r6\\scripts\\same.reds", "Beta", VirtualFileRelation.Identical, [first, second])], [], [], [], [], [], [], [], InstallationId: "install");
    }

    private static EvidenceDecision Decision(ProfileScanReceipt receipt, ConflictWorkItem item, string hash, string rationale)
        => new(receipt.ProfileName, item.Target, item.Providers, hash, rationale, DateTimeOffset.UtcNow, receipt.InstallationId!, item.Surface);
}
