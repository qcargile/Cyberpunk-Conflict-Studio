using ConflictStudio.App;
using ConflictStudio.Core;
using System.IO;
using System.Reflection;
using System.Windows.Controls;

namespace ConflictStudio.App.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ManagerModeSelectionTests
{
    private static readonly string[] ProfileNames = ["Alpha", "Beta"];

    [TestMethod]
    public void EditingTheInstanceClearsSelectionAndAnAmbiguousScanWaitsForAChoice()
    {
        WithGameDirectory(true, (window, root) =>
        {
            Select(window, "Mo2");
            string instance = Directory.CreateDirectory(Path.Combine(root, "instance")).FullName;
            string ini = Path.Combine(instance, "ModOrganizer.ini");
            File.WriteAllText(ini, string.Empty);
            foreach (string name in ProfileNames)
            {
                string folder = Directory.CreateDirectory(Path.Combine(instance, "profiles", name)).FullName;
                File.WriteAllText(Path.Combine(folder, "modlist.txt"), string.Empty);
            }
            TextBox location = Get<TextBox>(window, "Mo2RootTextBox");
            ComboBox profiles = Get<ComboBox>(window, "ProfileComboBox");
            location.Text = root;
            profiles.ItemsSource = new[] { new Mo2Profile("Alpha", Path.Combine(root, "profiles", "Alpha", "modlist.txt")) };
            profiles.SelectedIndex = 0;
            location.Text = ini;
            Assert.IsNull(profiles.SelectedItem);
            Assert.AreEqual(0, profiles.Items.Count);
            Get<Button>(window, "ScanProfileButton").RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(instance, location.Text);
            Assert.AreEqual(2, profiles.Items.Count);
            Assert.IsNull(profiles.SelectedItem);
            StringAssert.Contains(Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text, "Select the MO2 profile");
            File.WriteAllText(ini, "selected_profile=@ByteArray(Alpha)");
            Task restore = (Task)typeof(MainWindow).GetMethod("RestoreWorkspaceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [new ApplicationLaunchOptions("mo2", ini, "Missing", null)])!;
            Assert.IsTrue(restore.IsCompletedSuccessfully);
            StringAssert.Contains(Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text, "Missing");
            Get<Button>(window, "ScanProfileButton").RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Assert.IsNull(profiles.SelectedItem);
            Assert.IsNull(new WorkspacePreferenceStore(Path.Combine(root, "state")).Load());
            Task unresolved = (Task)typeof(MainWindow).GetMethod("RestoreWorkspaceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [new ApplicationLaunchOptions("mo2", Path.Combine(root, "absent"), "Authoring", null)])!;
            Assert.IsTrue(unresolved.IsCompletedSuccessfully);
            location.Text = ini;
            Get<Button>(window, "ScanProfileButton").RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Assert.IsNull(profiles.SelectedItem);
            StringAssert.Contains(Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text, "Authoring");
            Directory.CreateDirectory(Path.Combine(instance, "profiles", "Authoring"));
            File.WriteAllText(Path.Combine(instance, "profiles", "Authoring", "modlist.txt"), string.Empty);
            Assert.AreEqual(true, typeof(MainWindow).GetMethod("DiscoverMo2Location", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [ini]));
            Assert.AreEqual("Authoring", ((Mo2Profile)profiles.SelectedItem).Name);
        });
    }

    [TestMethod]
    [DataRow("", true)]
    [DataRow("", false)]
    [DataRow("   ", true)]
    [DataRow("missing", true)]
    public void ManualSelectionWithoutAnEnteredGameRootPromptsInsteadOfUsingWorkingDirectory(string path, bool archiveMarker)
    {
        WithGameDirectory(archiveMarker, (window, _) =>
        {
            Get<TextBox>(window, "Mo2RootTextBox").Text = path;
            Select(window, "Manual");
            Assert.AreEqual("Cyberpunk installation", Get<TextBlock>(window, "ManagerLocationLabel").Text);
            Assert.IsNull(Get<ComboBox>(window, "ProfileComboBox").SelectedItem);
            StringAssert.Contains(Get<TextBlock>(window, "WorkspaceStatusTextBlock").Text, "Choose the Cyberpunk installation folder");
            Select(window, "Mo2");
            Select(window, "Manual");
            Assert.IsNull(Get<ComboBox>(window, "ProfileComboBox").SelectedItem);
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExplicitGameRootStillSelectsTheManualProfile(bool relative)
    {
        WithGameDirectory(true, (window, root) =>
        {
            Get<TextBox>(window, "Mo2RootTextBox").Text = relative ? "." : root;
            Select(window, "Manual");
            ManualProfileOption option = (ManualProfileOption)Get<ComboBox>(window, "ProfileComboBox").SelectedItem;
            Assert.AreEqual(root, option.GameRoot);
        });
    }

    private static T Get<T>(MainWindow window, string name) where T : class => (T)window.FindName(name);

    private static void Select(MainWindow window, string kind)
    {
        ComboBox manager = Get<ComboBox>(window, "ManagerModeComboBox");
        manager.SelectedItem = manager.Items.OfType<ComboBoxItem>().Single(item => string.Equals(item.Tag?.ToString(), kind, StringComparison.OrdinalIgnoreCase));
    }

    private static void WithGameDirectory(bool archiveMarker, Action<MainWindow, string> action)
    {
        string root = Path.Combine(Path.GetTempPath(), "conflict-studio-manual-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        if (archiveMarker) Directory.CreateDirectory(Path.Combine(root, "archive", "pc", "content"));
        else
        {
            Directory.CreateDirectory(Path.Combine(root, "bin", "x64"));
            File.WriteAllText(Path.Combine(root, "bin", "x64", "Cyberpunk2077.exe"), string.Empty);
        }
        string previousDirectory = Environment.CurrentDirectory;
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                Environment.CurrentDirectory = root;
                window = new MainWindow(Path.Combine(root, "state"));
                typeof(MainWindow).GetField("_restoringWorkspace", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, true);
                action(window, root);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); Environment.CurrentDirectory = previousDirectory; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool completed = thread.Join(TimeSpan.FromSeconds(20));
        if (completed) Directory.Delete(root, true);
        Assert.IsTrue(completed);
        if (failure is not null) throw new AssertFailedException(failure.ToString(), failure);
    }
}
