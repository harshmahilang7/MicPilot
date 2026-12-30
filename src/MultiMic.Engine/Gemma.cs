using System.Net.Http.Json;
using System.Text.Json;

namespace MultiMic.Engine;

/// <summary>
/// The model that understands speech, on the graphics card. Translation and notes share one copy;
/// it is unloaded when nobody uses it any more.
/// </summary>
public sealed class Gemma
{
    private static readonly Lock Gate = new();
    private static Gemma? _shared;
    private static int _users;

    private readonly ModelProcess _process;
    private readonly Task _ready;

    private Gemma(string folder)
    {
        string model(string name) => Path.Combine(folder, "models", name);
        _process = new ModelProcess(Path.Combine(folder, "llama", "llama-server.exe"), "--port", "{port}", "--api-key", "{key}",
            "-m", model("gemma-e4b.gguf"), "--mmproj", model("gemma-mm.gguf"), "-ngl", "99", "-dev", File.Exists(Path.Combine(folder, "llama", "ggml-cuda.dll")) ? "CUDA0" : "Vulkan0",
            "-c", "16384", "-np", "2", "--no-webui", "--load-mode", "none");
        _ready = _process.HealthyAsync();
    }

    public static Gemma Acquire(string folder)
    {
        lock (Gate)
        {
            if (_shared is null || _shared._process.Failed) { _shared?._process.Dispose(); _shared = new Gemma(folder); }
            _users++;
            return _shared;
        }
    }

    public static void Release()
    {
        lock (Gate)
        {
            if (--_users > 0) return;
            _users = 0;
            _shared?._process.Dispose();
            _shared = null;
        }
    }

    public Task ReadyAsync => _ready;
    public bool Failed => _process.Failed;

    /// <param name="sound">48 kHz, or null for a question about text only.</param>
    public async Task<string> AskAsync(float[]? sound, string prompt, CancellationToken stop, int maxTokens = 150, string? role = null)
    {
        var content = new List<object>();
        if (sound is not null) content.Add(new { type = "input_audio", input_audio = new { data = Convert.ToBase64String(ModelProcess.Wav(ModelProcess.Down(sound, 3), 16000)), format = "wav" } });
        if (prompt.Length > 0) content.Add(new { type = "text", text = prompt });
        var messages = new List<object>();
        if (role is not null) messages.Add(new { role = "system", content = role });
        messages.Add(new { role = "user", content });
        var body = new { temperature = 0, max_tokens = maxTokens, chat_template_kwargs = new { enable_thinking = false }, messages };
        using HttpResponseMessage r = await _process.PostAsync("/v1/chat/completions", JsonContent.Create(body), stop);
        using JsonDocument json = JsonDocument.Parse(await r.Content.ReadAsStringAsync(stop));
        return json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
    }
}
