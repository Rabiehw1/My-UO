#nullable enable
using System;
using System.IO;
using ClassicUO.Game.UI.MyraWindows.Theme;
using ClassicUO.LegionScripting;
using Myra.Graphics2D.UI;
using Myra.Graphics2D.UI.WrapPanel;
using SDL3;
using Legion = ClassicUO.LegionScripting.LegionScripting;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Assistant;

internal sealed class RecordActionsTab : VerticalStackPanel
{
    internal const string Title = "Record Actions";

    private readonly ScriptRecorder _recorder = ScriptRecorder.Instance;
    private readonly MyraLabel _status = new("", MyraLabel.TextStyle.P);
    private readonly MyraLabel _feedback = new("", MyraLabel.TextStyle.P) { Wrap = true };
    private readonly MyraLabel _preview = new("", MyraLabel.TextStyle.P);
    private readonly MyraButton _record;
    private readonly MyraButton _pause;
    private readonly MyraButton _clear;
    private readonly MyraButton _copy;
    private readonly MyraButton _save;
    private bool _includePauses = true;
    private int _previewCount = -1;

    internal RecordActionsTab()
    {
        Spacing = 8;
        _record = DesktopAssistantTheme.ActivityButton("Start recording", "Stop recording", () => _recorder.IsRecording, () =>
        {
            if (_recorder.IsRecording)
                _recorder.StopRecording();
            else if (World.Instance?.InGame == true)
                _recorder.StartRecording();

            _feedback.Text = "";
            Refresh();
        });
        _pause = DesktopAssistantTheme.ActionButton("Pause", () =>
        {
            if (_recorder.IsPaused)
                _recorder.ResumeRecording();
            else
                _recorder.PauseRecording();
            Refresh();
        });
        _clear = DesktopAssistantTheme.ActionButton("Clear recording", () =>
        {
            _recorder.ClearRecording();
            _feedback.Text = "";
            Refresh();
        });
        _copy = DesktopAssistantTheme.ActionButton("Copy Python", () =>
        {
            _feedback.Text = SDL.SDL_SetClipboardText(_recorder.GenerateScript(_includePauses))
                ? "Python copied to clipboard."
                : "Could not copy the script.";
        });
        _save = DesktopAssistantTheme.ActionButton("Save to Library", Save);

        var controls = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 4, UniformSizing = false };
        controls.Widgets.Add(_record);
        controls.Widgets.Add(_pause);
        controls.Widgets.Add(_clear);
        var export = new WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 4, UniformSizing = false };
        export.Widgets.Add(_copy);
        export.Widgets.Add(_save);

        Widgets.Add(DesktopAssistantTheme.Group("Recording",
            controls, _status,
            MyraCheckButton.CreateWithCallback(_includePauses, value =>
            {
                _includePauses = value;
                _previewCount = -1;
                Refresh();
            }, "Include pauses between actions")));
        Widgets.Add(DesktopAssistantTheme.Group("Python script",
            new ScrollViewer { Content = _preview, Height = 220, HorizontalAlignment = HorizontalAlignment.Stretch },
            export, _feedback));
        Refresh();
    }

    internal void Refresh()
    {
        bool recording = _recorder.IsRecording;
        int count = _recorder.ActionCount;
        string state = recording ? (_recorder.IsPaused ? "Paused" : "Recording") : "Stopped";
        string status = $"{state} · {count} recorded";
        if (_status.Text != status)
            _status.Text = status;

        _record.Enabled = recording || World.Instance?.InGame == true;
        _pause.Enabled = recording;
        _pause.Text = _recorder.IsPaused ? "Resume" : "Pause";
        _clear.Enabled = _copy.Enabled = _save.Enabled = !recording && count > 0;

        if (recording)
        {
            if (_previewCount != -1)
                _preview.Text = "Stop recording to preview the Python script.";
            _previewCount = -1;
        }
        else if (count != _previewCount)
        {
            _previewCount = count;
            _preview.Text = count == 0 ? "Record actions in the game to generate a Python script."
                : _recorder.GenerateScript(_includePauses);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Legion.ScriptPath);
            string name = $"recorded_script_{DateTime.Now:yyyyMMdd_HHmmss_fff}.py";
            string path = Path.Combine(Legion.ScriptPath, name);
            using (var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew)))
                writer.Write(_recorder.GenerateScript(_includePauses));
            Legion.LoadScriptsFromFile();
            ScriptManagerWindow.Instance?.Refresh();
            _feedback.Text = $"Saved {name}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _feedback.Text = ex.Message;
        }
    }
}
