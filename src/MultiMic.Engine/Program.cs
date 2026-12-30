#if TOOLS
using System.Diagnostics;
#endif
using MultiMic.Core;
using MultiMic.Engine;

if (args.Contains("--service"))
{
    WindowsSession.NoErrorBoxes();
    int at = Array.IndexOf(args, "--settings"), tray = Array.IndexOf(args, "--tray");
    AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"The engine failed: {e.ExceptionObject}");
    return EngineService.Run(at >= 0 && at + 1 < args.Length ? args[at + 1] : Settings.DefaultPath, args.Contains("--muted"), tray >= 0 && tray + 1 < args.Length && int.TryParse(args[tray + 1], out int id) ? id : null);
}

#if TOOLS
if (args is ["--test-virtual-mic", var length, ..]) return VirtualMicTest.Run(int.Parse(length), args.Contains("--raw"));
if (args is ["--measure-delay", var micName, var span]) return VirtualMicTest.MeasureDelay(micName, int.Parse(span));
if (args is ["--open-close", var time, var hold]) return VirtualMicTest.OpenClose(int.Parse(time), int.Parse(hold));
if (args is ["--holes", var listenFor]) return LevelWatch.Holes(int.Parse(listenFor));
if (args is ["--levels", var watchFor]) return LevelWatch.Run(int.Parse(watchFor));
if (args is ["--test-gaps", var playFor]) return LevelWatch.Gaps(int.Parse(playFor));
if (args is ["--test-sidetone"]) return SidetoneTest.Run();
if (args is ["--test-noise-levels", .. var voices]) return NoiseTest.Levels(voices);
if (args is ["--test-noise", var wav]) return NoiseTest.Run(wav);

if (args is ["--test-voice-file", var recordingPath])
{
    float[]? got = null;
    using var fromFile = new VoiceFile(recordingPath, v => got = v);
    var since = Stopwatch.StartNew();
    while (fromFile.Step is VoiceStep.Recording or VoiceStep.Checking && since.Elapsed.TotalSeconds < 40) Thread.Sleep(50);
    Log.Write($"{fromFile.Step} after {since.Elapsed.TotalSeconds:F1} s, sample {(got?.Length ?? 0) / 48000.0:F1} s {fromFile.Problem}");
    return 0;
}
if (args is ["--test-listening", var listenTools, var listenClips]) return NotesTest.Listen(listenTools, listenClips);
if (args is ["--test-parts", var partFolder, var partName]) return NotesTest.Parts(partFolder, partName);
if (args is ["--test-own-mute"]) return NotesTest.OwnMute();
if (args is ["--test-leak", var leakFor]) return LeakTest.Run(int.Parse(leakFor));
if (args is ["--test-echo", var echoClips]) return EchoTest.Run(echoClips);
if (args is ["--play-on", var playDevice, var playClip]) return EchoTest.Play(playDevice, playClip);
if (args is ["--test-echo-live", var liveMic, var liveFor]) return EchoTest.Live(liveMic, int.Parse(liveFor));
if (args is ["--test-echo-path", var pathDevice, var pathFor]) return EchoTest.Route(pathDevice, int.Parse(pathFor));
if (args is ["--test-echo-trouble", var troubleClips]) return EchoTest.Trouble(troubleClips);
if (args is ["--test-echo-trouble", var shownClips, "show"]) return EchoTest.Trouble(shownClips, true);
if (args is ["--test-echo-endless", var endlessClips]) return EchoTest.Endless(endlessClips);
if (args is ["--test-meeting", var meetTools, var meetOut, var meetClips, .. var meetWho]) return NotesTest.Meeting(meetTools, meetOut, meetClips, meetWho);
if (args is ["--test-notes", var noteModels, var noteFolder, .. var said]) return TranslateTest.Notes(noteModels, noteFolder, said);
if (args is ["--test-translate", var toolFolder, var speaker, var saveAs, .. var sentences]) return TranslateTest.Run(toolFolder, speaker, saveAs, sentences);
if (args is ["--test-hearing", var hearTools, var hearOut]) return Translator.TestHearing(hearTools, hearOut);
if (args is ["--test-improve", var improveTools, var improveCopy]) return Translator.TestImprove(improveTools, improveCopy);
if (args is ["--test-voices", var voiceTools, var voiceOut]) return Translator.CompareVoices(voiceTools, voiceOut);
if (args is ["--test-others", var toneFile]) return OthersCapture.Test(toneFile);
if (args is ["--test-cuts", var speechFile, var useNoise, var useVoice, var roomDb]) return CutTest.Run(speechFile, useNoise == "1", useVoice == "1", double.Parse(roomDb));
if (args is ["--test-pitch", .. var pitchFiles])
{
    foreach (string f in pitchFiles) { byte[] raw = File.ReadAllBytes(f); var x = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, x, 0, x.Length * 4); Log.Write($"{Path.GetFileName(f)}: {SpeechStyle.Measure(x)}"); }
    return 0;
}
if (args is ["--test-samples", var mine, var notMine]) return VoiceTest.Samples(mine, notMine);
if (args is ["--test-voice", var person, var second]) return VoiceTest.Run(person, second);

if (args is ["--replay", var traceFile, var addDb])
{
    // Runs the selection again over a trace. addDb corrects the first mic's SNR in old traces.
    var replay = new SourceSelector();
    string? was = null;
    foreach (string line in File.ReadLines(traceFile))
    {
        string[] part = line.Split(';');
        MicState[] then = [.. part[3..].Where(p => p != "").Select(p => p.Split(',')).Select(p =>
            new MicState(p[0], int.Parse(p[0]), true, p[1] == "1", float.Parse(p[2]) + (p[0] == "0" ? float.Parse(addDb) : 0)))];
        if (then.Length < 2) continue;
        string? now2 = replay.Update(then, double.Parse(part[1]));
        if (now2 != was) Log.Write($"at {double.Parse(part[0]) / 1000:F1} s: mic {now2}");
        was = now2;
    }
    return 0;
}

// Test harness: listens to every mic and reports which one would be live.
// No audio is stored or sent anywhere.
int seconds = args.Length > 0 && int.TryParse(args[0], out int s) ? s : 0;
bool stop = false;
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop = true; };

using var manager = new MicManager(args.Contains("--bluetooth"));
var selector = new SourceSelector();
var clock = Stopwatch.StartNew();
TimeSpan last = clock.Elapsed, nextPrint = TimeSpan.Zero;
string? lastActive = null;
(TimeSpan At, TimeSpan Cpu)? warm = null; // startup and JIT cost is measured separately

// Which apps are recording, refreshed every second off the selection loop.
var usage = new Thread(() =>
{
    using var micUsage = new MicUsage();
    string shown = "";
    while (!Volatile.Read(ref stop))
    {
        try
        {
            string users = string.Join(", ", micUsage.Read().Select(u => $"{u.App} -> {u.Device}").Order());
            if (users != shown) Log.Write($"Apps using a mic: {(users == "" ? "none" : users)}");
            shown = users;
        }
        catch (Exception ex) { Log.Write($"Cannot read mic users: {ex.Message}"); }
        Thread.Sleep(1000);
    }
}) { IsBackground = true };
if (args.Contains("--apps")) usage.Start();

// Optional trace of levels and decisions (never audio), for tuning the selection.
int traceArg = Array.IndexOf(args, "--trace");
using StreamWriter? trace = traceArg >= 0 && traceArg + 1 < args.Length ? new StreamWriter(args[traceArg + 1]) : null;

while (!stop && (seconds == 0 || clock.Elapsed.TotalSeconds < seconds))
{
    Thread.Sleep(10);
    TimeSpan now = clock.Elapsed;
    IReadOnlyList<MicCapture> mics = manager.Mics;
    var states = new MicState[mics.Count];
    for (int i = 0; i < states.Length; i++)
    {
        FrameStats f = mics[i].Stats;
        states[i] = new MicState(mics[i].Id, i, !mics[i].NeedsReopen && !f.IsFaulty, f.IsVoice, f.SnrDb);
    }
    string? active = selector.Update(states, (now - last).TotalMilliseconds);
    trace?.WriteLine($"{now.TotalMilliseconds:F0};{(now - last).TotalMilliseconds:F1};{mics.FirstOrDefault(m => m.Id == active)?.Name};" +
        string.Join(";", states.Select(s => $"{s.Rank},{(s.IsVoice ? 1 : 0)},{s.SnrDb:F1}")));
    last = now;
    if (warm is null && now.TotalSeconds >= 5)
    {
        using var self = Process.GetCurrentProcess();
        warm = (now, self.TotalProcessorTime);
        Log.Write($"Startup CPU: {self.TotalProcessorTime.TotalMilliseconds:F0} ms");
    }

    if (active != lastActive)
    {
        Log.Write($"LIVE: {mics.FirstOrDefault(m => m.Id == active)?.Name ?? "none"}");
        lastActive = active;
    }
    if (now >= nextPrint)
    {
        nextPrint = now + TimeSpan.FromSeconds(1);
        Log.Write(string.Join("  |  ", mics.Select(m =>
            $"{(m.Id == active ? "*" : " ")}{m.Name} {m.Stats.RmsDb,5:F0} dB floor {m.Stats.NoiseFloorDb,4:F0}{(m.Stats.IsVoice ? " VOICE" : "")}{(m.Stats.IsFaulty ? " FAULT" : "")}")));
    }
}

using var me = Process.GetCurrentProcess();
if (warm is { } start)
{
    double wallMs = (clock.Elapsed - start.At).TotalMilliseconds;
    double cpu = (me.TotalProcessorTime - start.Cpu).TotalMilliseconds / wallMs * 100;
    Log.Write($"After warm-up: CPU {cpu:F2}% of one core, {cpu / Environment.ProcessorCount:F3}% of the PC; RAM {me.WorkingSet64 / 1048576} MB");
    if (args.Contains("--threads"))
        foreach (ProcessThread t in me.Threads.Cast<ProcessThread>().OrderByDescending(t => t.TotalProcessorTime).Take(6))
            Log.Write($"  thread {t.Id}: {t.TotalProcessorTime.TotalMilliseconds:F0} ms total");
}
foreach (MicCapture m in manager.Mics) Log.Write($"{m.Name}: {m.Frames} frames in {clock.Elapsed.TotalSeconds:F1} s");
return 0;
#else
return 1;
#endif
