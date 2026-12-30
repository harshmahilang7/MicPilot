# Building MicPilot

Needs the .NET 10 SDK, and [usbip-win2](https://github.com/vadimgrn/usbip-win2) 0.9.8.1 for the virtual microphone.
MicPilot always attaches it with `--receive-mode low-latency`; the default mode of that version can crash Windows.

```powershell
dotnet build MultiMic.slnx -c Release -p:Tools=false   # without the test tools
dotnet test tests/MultiMic.Core.Tests
```

The camera is C++ and is built with [Zig](https://ziglang.org) 0.17: `sh src/MultiMic.Camera/build.sh <path to zig>`.
The programs still carry the project's first name, MultiMic.

The setup is made with [Inno Setup](https://jrsoftware.org/isinfo.php) 7: `setup/build.sh`, which says what it needs.

GitHub builds the setup from the source code with every change: see `.github/workflows/build.yml` and the Actions page.
