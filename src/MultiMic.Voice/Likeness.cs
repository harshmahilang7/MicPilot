namespace MultiMic.Voice;

/// <summary>Used to find the sample that makes the most natural voice.</summary>
public static class Likeness
{
    /// <summary>How much each recording sounds like the person in the first folder. 48 kHz mono float files.</summary>
    public static int Compare(string mine, string spoken)
    {
        using var model = new SpeakerModel(Path.Combine(AppContext.BaseDirectory, "Model", "speaker.onnx"));
        float[] Describe(string path)
        {
            byte[] raw = File.ReadAllBytes(path);
            var x = new float[raw.Length / 4];
            Buffer.BlockCopy(raw, 0, x, 0, x.Length * 4);
            return model.Describe(new Resampler().Down(x))!;
        }
        float[][] real = [.. Directory.GetFiles(mine, "*.f32").Select(Describe)];
        var middle = new float[real[0].Length];
        foreach (float[] r in real) for (int i = 0; i < middle.Length; i++) middle[i] += r[i];
        middle = SpeakerModel.Unit(middle);
        Console.WriteLine("real recordings against their average: " + string.Join(" ", real.Select(r => $"{SpeakerModel.Match(r, middle):F2}")));
        foreach (string f in Directory.GetFiles(spoken, "*.f32").Order()) Console.WriteLine(FormattableString.Invariant($"{SpeakerModel.Match(Describe(f), middle):F3} {Path.GetFileNameWithoutExtension(f)}"));
        return 0;
    }
}
