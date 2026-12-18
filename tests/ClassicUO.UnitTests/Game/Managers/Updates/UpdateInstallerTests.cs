#nullable enable

using System;
using System.IO;
using System.Threading;
using ClassicUO.Configuration;
using ClassicUO.Game.Managers.Updates;
using FluentAssertions;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Updates;

public sealed class UpdateInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "UpdateInstallerTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _release;
    private readonly string _install;

    public UpdateInstallerTests()
    {
        _release = Path.Combine(_root, "release");
        _install = Path.Combine(_root, "install");
        Directory.CreateDirectory(_release);
        Directory.CreateDirectory(_install);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void StartupWaitsForInstallEvenBeforeMarkerExists()
    {
        using var lease = CrossProcessPathLock.TryAcquire(_install, TimeSpan.Zero);
        Assert.NotNull(lease);
        Exception? error = null;
        var startup = new Thread(() => error = Record.Exception(() =>
            UpdateInstaller.RecoverOnStartup(_install, TimeSpan.Zero)));
        startup.Start();
        startup.Join();
        Assert.IsType<IOException>(error);
    }

    [Fact]
    public void IncompleteBackupBlocksRecoveryAndRetainsJournal()
    {
        Write(_install, ".update-in-progress", "replacing\n30.0.0\n30.0.1");
        Write(_install, ".update-recovery/old-files.txt", "app.dll");
        Write(_install, ".update-recovery/new-files.txt", "added.dll");
        Write(_install, "added.dll", "added");
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.RecoverOnStartup(_install));
        Assert.True(File.Exists(Path.Combine(_install, ".update-in-progress")));
        Assert.True(File.Exists(Path.Combine(_install, "added.dll")));
        Write(_install, ".update-recovery/files/app.dll", "previous");
        Assert.True(UpdateInstaller.RecoverOnStartup(_install));
        Assert.False(UpdateInstaller.RecoverOnStartup(_install));
        Assert.Equal("previous", Read(_install, "app.dll"));
        Assert.False(File.Exists(Path.Combine(_install, "added.dll")));
    }

    [Fact]
    public void RecoverOnStartup_RestoresReplacedFilesAndRemovesNewFiles()
    {
        Write(_install, "program.dll", "partial");
        Write(_install, "new.dll", "new");
        Write(_install, "settings.json", "player settings");
        Write(_install, ".update-in-progress", "30.0.0");
        Write(_install, Path.Combine(".update-recovery", "new-files.txt"), "new.dll");
        Write(_install, Path.Combine(".update-recovery", "files", "program.dll"), "previous");

        UpdateInstaller.RecoverOnStartup(_install).Should().BeTrue();

        Read(_install, "program.dll").Should().Be("previous");
        Read(_install, "settings.json").Should().Be("player settings");
        File.Exists(Path.Combine(_install, "new.dll")).Should().BeFalse();
        UpdateInstaller.RecoverOnStartup(_install).Should().BeFalse();
    }

    [Fact]
    public void ReplaceFiles_ExistingProgramFile_IsReplacedAndOldCopyKeptAsBackup()
    {
        Write(_install, "LordBritishKW.dll", "old");
        Write(_release, "LordBritishKW.dll", "new");

        UpdateInstaller.ReplaceFiles(_release, _install);

        Read(_install, "LordBritishKW.dll").Should().Be("new");
        Read(_install, "LordBritishKW.dll" + UpdateInstaller.BACKUP_SUFFIX).Should().Be("old");
    }

    [Fact]
    public void ReplaceFiles_NewFileInSubfolder_IsAdded()
    {
        Write(_release, Path.Combine("iplib", "os.py"), "new");

        UpdateInstaller.ReplaceFiles(_release, _install);

        Read(_install, Path.Combine("iplib", "os.py")).Should().Be("new");
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("Data/Profiles/account/profile.json")]
    [InlineData("LegionScripts/my_script.py")]
    public void ReplaceFiles_PlayerFile_IsNotOverwritten(string relativePath)
    {
        Write(_install, relativePath, "mine");
        Write(_release, relativePath, "shipped");

        UpdateInstaller.ReplaceFiles(_release, _install);

        Read(_install, relativePath).Should().Be("mine");
        File.Exists(Path.Combine(_install, relativePath + UpdateInstaller.BACKUP_SUFFIX)).Should().BeFalse();
    }

    [Fact]
    public void ReplaceFiles_FolderNamedLikePreservedFolder_IsStillUpdated()
    {
        Write(_install, Path.Combine("DataTools", "tool.dll"), "old");
        Write(_release, Path.Combine("DataTools", "tool.dll"), "new");

        UpdateInstaller.ReplaceFiles(_release, _install);

        Read(_install, Path.Combine("DataTools", "tool.dll")).Should().Be("new");
    }

    [Fact]
    public void DeleteBackups_RemovesOnlyBackupFiles()
    {
        Write(_install, "LordBritishKW.dll", "new");
        Write(_install, "LordBritishKW.dll" + UpdateInstaller.BACKUP_SUFFIX, "old");
        Write(_install, Path.Combine("lib", "native.so" + UpdateInstaller.BACKUP_SUFFIX), "old");

        UpdateInstaller.DeleteBackups(_install);

        File.Exists(Path.Combine(_install, "LordBritishKW.dll")).Should().BeTrue();
        Directory.GetFiles(_install, "*" + UpdateInstaller.BACKUP_SUFFIX, SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public void DeleteBackups_DoesNotRemovePlayerFilesOrUncommittedUpdateBackups()
    {
        Write(_install, "LordBritishKW.dll" + UpdateInstaller.BACKUP_SUFFIX, "old");
        Write(_install, "Data/Profiles/character" + UpdateInstaller.BACKUP_SUFFIX, "player backup");
        Write(_install, ".update-in-progress", "26.100.1");

        UpdateInstaller.DeleteBackups(_install);
        File.Exists(Path.Combine(_install, "LordBritishKW.dll" + UpdateInstaller.BACKUP_SUFFIX)).Should().BeTrue();

        File.Delete(Path.Combine(_install, ".update-in-progress"));
        UpdateInstaller.DeleteBackups(_install);
        File.Exists(Path.Combine(_install, "LordBritishKW.dll" + UpdateInstaller.BACKUP_SUFFIX)).Should().BeFalse();
        File.Exists(Path.Combine(_install, "Data/Profiles/character" + UpdateInstaller.BACKUP_SUFFIX)).Should().BeTrue();
    }

    private static void Write(string directory, string relativePath, string content)
    {
        string path = Path.Combine(directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string directory, string relativePath) => File.ReadAllText(Path.Combine(directory, relativePath));
}
