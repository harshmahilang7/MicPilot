using System.Text.Json;
using MultiMic.Core;

namespace MultiMic.Engine;

/// <summary>Applies <see cref="MicMuteKeeper"/> to Windows. Sleeps unless muted or something is still to be given back.</summary>
public sealed class AppMuter : IDisposable
{
    private readonly string _path;
    private readonly Lazy<MicUsage> _usage;
    private readonly MicMuteKeeper _keeper;
    private readonly AutoResetEvent _wake = new(true);
    private readonly Thread _thread;
    private string _saved = "";
    private volatile bool _muteAll, _stop;

    /// <param name="usage">Also the lock that guards its use.</param>
    public AppMuter(string path, Lazy<MicUsage> usage, bool muteAll)
    {
        (_path, _usage, _muteAll) = (path, usage, muteAll);
        string[] held = [];
        try { if (File.Exists(path)) held = JsonSerializer.Deserialize<string[]>(_saved = File.ReadAllText(path)) ?? []; }
        catch (Exception ex) { Log.Write($"Cannot read the list of muted mics: {ex.Message}"); }
        _keeper = new MicMuteKeeper(held);
        _thread = new Thread(Work) { IsBackground = true, Name = "App mute" };
        _thread.Start();
    }

    /// <summary>Some mic is muted by the global mute, or about to be given back.</summary>
    public bool Holding => _muteAll || _holding;
    private volatile bool _holding;

    public bool MuteAll { set { if (_muteAll != value) { _muteAll = value; _wake.Set(); } } }

    private void Work()
    {
        // Get to know the devices beforehand, so that the first mute is instant too.
        try { lock (_usage) _usage.Value.ReadDirect(); } catch (Exception ex) { Log.Write($"Reading apps: {ex.Message}"); }
        bool applied = false;
        while (!_stop)
        {
            int wait = Timeout.Infinite;
            try
            {
                lock (_usage)
                {
                    bool mute = _muteAll;
                    Apply(mute, quick: mute != applied);
                    applied = mute;
                    _holding = _keeper.Held.Count > 0;
                    // While muted, apps that start recording are caught too.
                    wait = _muteAll ? 300 : _keeper.Held.Count > 0 ? 2000 : Timeout.Infinite;
                }
            }
            catch (Exception ex) { Log.Write($"Muting apps: {ex.Message}"); wait = 300; }
            _wake.WaitOne(wait);
        }
    }

    private void Apply(bool muteAll, bool quick)
    {
        if (!muteAll && _keeper.Held.Count == 0) return;
        var (present, used) = _usage.Value.ReadDirect(quick);
        IReadOnlyDictionary<string, bool> changes = _keeper.Update(muteAll, used, present);
        if (changes.Count == 0) return;
        if (muteAll) Save(); // first the note, then the act, so that a crash in between is harmless
        _usage.Value.SetMuted(changes);
        Save();
    }

    private void Save()
    {
        string json = JsonSerializer.Serialize(_keeper.Held);
        if (json == _saved) return;
        try
        {
            if (_keeper.Held.Count == 0) File.Delete(_path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                File.WriteAllText(_path, json);
            }
            _saved = json;
        }
        catch (Exception ex) { Log.Write($"Cannot save the list of muted mics: {ex.Message}"); }
    }

    /// <summary>Gives every mic back.</summary>
    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(3000);
        try { lock (_usage) Apply(false, quick: true); } catch (Exception ex) { Log.Write($"Unmuting apps: {ex.Message}"); }
    }
}
