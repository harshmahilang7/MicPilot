namespace MultiMic.Core;

/// <param name="To">File, or the folder an archive is unpacked into, below the folder of the models.</param>
/// <param name="Proof">For archives: a file that is there once it is unpacked.</param>
/// <param name="Nvidia">Only for PCs with an NVIDIA card (true) or without one (false).</param>
public sealed record AiFile(string Url, long Size, string Hash, string To, string? Proof = null, bool? Nvidia = null)
{
    public bool Fits(bool nvidia) => Nvidia is null || Nvidia == nvidia;
    public bool Present(string folder) => Proof is null ? new FileInfo(Path.Combine(folder, To)) is { Exists: true } f && f.Length == Size : File.Exists(Path.Combine(folder, Proof));
}

/// <summary>
/// The AI parts the user can add, in the setup or later. They come from their makers' own pages, each
/// pinned to one version and checked against its SHA-256.
/// </summary>
public static class AiParts
{
    public const string Notes = "notes", English = "english", Hindi = "hindi";
    public static readonly string[] All = [Notes, English, Hindi];

    private static readonly AiFile[] Understanding =
    [
        new("https://github.com/ggml-org/llama.cpp/releases/download/b13747/llama-b13747-bin-win-cuda-13.5-x64.zip", 230511846, "2f4e59336ab3e4e9cc1ab995431312fa2a51dedc458e4d07b490208f169e2132", @"llama", @"llama\ggml-cuda.dll", true),
        new("https://github.com/ggml-org/llama.cpp/releases/download/b13747/cudart-llama-bin-win-cuda-13.5-x64.zip", 426314199, "c2bf4cc202bfbaaa7a0b75f5082457c3811326947bb216059b72839d844e9cba", @"llama", @"llama\cublasLt64_13.dll", true),
        new("https://github.com/ggml-org/llama.cpp/releases/download/b13747/llama-b13747-bin-win-vulkan-x64.zip", 31199959, "d59fc922d5e0a133ea489d1167b1887c5b1e890160aa5a9b499b4d7e013b6b62", @"llama", @"llama\ggml-vulkan.dll", false),
        new("https://huggingface.co/ggml-org/gemma-4-E4B-it-GGUF/resolve/8903cb408c7df39cde2ed15fac397e6d7be92951/mmproj-gemma-4-E4B-it-Q8_0.gguf", 559874848, "9257f21a0f5358204b4a612cff83fad2e56412f4f607f0049331ce60c0cf9d34", @"models\gemma-mm.gguf"),
        new("https://huggingface.co/ggml-org/gemma-4-E4B-it-GGUF/resolve/8903cb408c7df39cde2ed15fac397e6d7be92951/gemma-4-E4B-it-Q4_0.gguf", 4590807392, "a555b900214b477d8880e7832e0b8925e139b0159640036b09fe472b6f2097f2", @"models\gemma-e4b.gguf"),
    ];
    private static readonly AiFile[] Voices =
    [
        new("https://github.com/CrispStrobe/CrispASR/releases/download/v0.8.61/crispasr-windows-x86_64-cuda13.zip", 615309198, "3de98a08ba70cc2f4ff89faba7c421eda56b12bd042307db2f2483b4cd316009", @"crisp", @"crisp\ggml-cuda.dll", true),
        new("https://github.com/CrispStrobe/CrispASR/releases/download/v0.8.61/crispasr-windows-x86_64-vulkan.zip", 38348609, "528de6bcf1c98691a7c6900ab2599c194725b62613b77429ea534b43b70a8071", @"crisp", @"crisp\ggml-vulkan.dll", false),
    ];

    /// <summary>All a part needs, in the order in which it is fetched.</summary>
    public static AiFile[] Files(string part, bool nvidia) => [.. (part switch
    {
        Notes => Understanding,
        English => [.. Understanding, .. Voices,
            new("https://huggingface.co/cstr/qwen3-tts-tokenizer-12hz-GGUF/resolve/344e279551177654762e5c7d39e217834325f222/qwen3-tts-tokenizer-12hz-q8_0.gguf", 290623616, "f6d22c592c456092682796435a34e26af4a0932e162402d0a17780137358d55b", @"models\tts-tok.gguf"),
            new("https://huggingface.co/cstr/qwen3-tts-1.7b-base-GGUF/resolve/1d9fa40e85c64e699f3f9fea5aa7fc69a7b2d4ff/qwen3-tts-12hz-1.7b-base-q8_0.gguf", 2066258176, "bbb93ab1f4a3f771f94fc6f68404b2b969bdf3b14c6303473dbf64c63011520d", @"models\tts-1.7b.gguf")],
        Hindi => [.. Understanding, .. Voices,
            new("https://huggingface.co/cstr/chatterbox-GGUF/resolve/c45504bb8d55473a2213db17ec472ed11b69056a/chatterbox-v3-s3gen-q8_0.gguf", 364590688, "ad2d99210a469e7d5ee66780a1e2e8604473e2dcc2ee09cef3409dbed2015c83", @"models\chatterbox-v3-s3gen-q8_0.gguf"),
            new("https://huggingface.co/cstr/chatterbox-GGUF/resolve/c45504bb8d55473a2213db17ec472ed11b69056a/chatterbox-v3-t3-q8_0.gguf", 639286176, "c896a0d882aedd61083e5ea1b6764e52fa09a5734cba54b55fdcec18036e8211", @"models\chatterbox-v3-t3-q8_0.gguf")],
        _ => Array.Empty<AiFile>(),
    }).Where(f => f.Fits(nvidia))];

    public static AiFile[] Missing(string part, string folder, bool nvidia) => [.. Files(part, nvidia).Where(f => !f.Present(folder))];
}

/// <summary>What the window shows of a part.</summary>
/// <param name="Bytes">Still to download.</param>
/// <param name="Percent">Null when it is not being fetched.</param>
public sealed record AiPart(string Name, long Bytes, int? Percent, string? Problem)
{
    public bool Installed => Bytes == 0;
}
