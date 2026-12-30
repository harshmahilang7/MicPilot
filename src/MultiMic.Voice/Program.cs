using System.Runtime.InteropServices;
using MultiMic.Core;
using MultiMic.Voice;

#if TOOLS
if (args is ["--mix", var models, var clips, var results, var threads, var chunk]) return Benchmark.Mix(models, clips, results, int.Parse(threads), int.Parse(chunk));
if (args is ["--recognise", var isolation, var speakers, var recordings]) return Benchmark.Recognise(isolation, speakers, recordings);
if (args is ["--conversation", var all, var first, var next, ..]) return Benchmark.Conversation(all, first, next, args.Contains("--show"));
if (args is ["--samples", var folder, var person, var second]) return Benchmark.Samples(folder, person, second);
#endif
if (args is ["--like", var mineFolder, var spokenFolder]) return Likeness.Compare(mineFolder, spokenFolder);
if (args is ["--who"])
{
    // For the notes: in come recordings (a count, then samples, 48 kHz), out goes for each what its voice
    // is like (a count, then numbers; none when it is too short). A count of 0 ends it.
    using Stream from = Console.OpenStandardInput(), to = Console.OpenStandardOutput();
    using var describer = new SpeakerModel(Path.Combine(AppContext.BaseDirectory, "Model", "speaker.onnx"));
    var length = new int[1];
    try
    {
        while (true)
        {
            from.ReadExactly(MemoryMarshal.AsBytes(length.AsSpan()));
            if (length[0] is <= 0 or > AudioFormat.SampleRate * 120) return 0;
            var speech = new float[length[0]];
            from.ReadExactly(MemoryMarshal.AsBytes(speech.AsSpan()));
            float[] like = describer.Describe(new Resampler().Down(speech)) ?? [];
            to.Write(BitConverter.GetBytes(like.Length));
            to.Write(MemoryMarshal.AsBytes(like.AsSpan()));
            to.Flush();
        }
    }
    catch (Exception ex) when (ex is EndOfStreamException or IOException) { return 0; }
}
if (args is not ["--run"]) return 1;

// Live use by the engine. In: the number of samples of the person's recording and the recording,
// then 10 ms frames without end. Out: a count and that many samples, first an empty one when ready.
// All 48 kHz mono float. Ends when the engine closes the pipe or dies.
using Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
try
{
    var count = new int[1];
    input.ReadExactly(MemoryMarshal.AsBytes(count.AsSpan()));
    if (count[0] is <= 0 or > AudioFormat.SampleRate * 60) return 1;
    var recording = new float[count[0]];
    input.ReadExactly(MemoryMarshal.AsBytes(recording.AsSpan()));
    string model = Path.Combine(AppContext.BaseDirectory, "Model");
    float[] registered = new Resampler().Down(recording);
    using var isolator = new VoiceIsolator(model, registered, threads: 1);
    bool report = Environment.GetEnvironmentVariable("MULTIMIC_VOICE_LOG") is not null; // for tests
    int heardFrames = 0;
    using var watch = new SpeakerWatch(Path.Combine(model, "speaker.onnx"), registered)
    {
        Changed = report ? (open, match) => Console.Error.WriteLine($"guard {(open ? "open" : "CLOSED")} at {heardFrames / 100.0:F2}s match {match:F2}") : null,
    };
    Resampler down = new(), up = new();
    up.Up(isolator.Process(down.Down(new float[AudioFormat.SampleRate / 2]))); // the first run is slow
    Send([]);
    var frame = new float[AudioFormat.FrameSamples];
    while (true)
    {
        input.ReadExactly(MemoryMarshal.AsBytes(frame.AsSpan()));
        heardFrames++;
        float[] result = isolator.Process(down.Down(frame));
        watch.Process(result);
        if (result.Length > 0) Send(up.Up(result));
    }
}
catch (Exception ex) when (ex is EndOfStreamException or IOException) { return 0; }

void Send(float[] samples)
{
    var message = new byte[4 + samples.Length * 4];
    BitConverter.TryWriteBytes(message, samples.Length);
    MemoryMarshal.AsBytes(samples.AsSpan()).CopyTo(message.AsSpan(4));
    output.Write(message);
    output.Flush();
}
