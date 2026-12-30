using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiMic.Engine;

/// <summary>
/// Turns the real cameras off for all of Windows by disabling the devices. (The camera permission
/// in the registry was tried: it kept no app out.) This needs administrator rights, so a scheduled
/// task does it, which the user allows once; its program lies in Program Files.
/// </summary>
public sealed unsafe partial class CameraSwitch
{
    private const string TaskFolder = @"\MultiMic\", Off = "Camera off", On = "Camera on";
    private const string CameraClass = "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}";
    private static string Installed => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MultiMic", "MultiMic.Camera.exe");
    private readonly Lock _gate = new();
    private volatile bool _allowed, _tasks, _failed, _busy;

    public CameraSwitch() => Recheck();

    /// <summary>Read from Windows: true when there are cameras and all are disabled.</summary>
    public static bool IsOff
    {
        get
        {
            const uint byClass = 0x200, present = 0x100, disabled = 22;
            if (CM_Get_Device_ID_List_SizeW(out uint size, CameraClass, byClass | present) != 0 || size < 2) return false;
            var names = new char[size];
            if (CM_Get_Device_ID_ListW(CameraClass, names, size, byClass | present) != 0) return false;
            string[] cameras = new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return cameras.Length > 0 && cameras.All(id => CM_Locate_DevNodeW(out uint node, id, 0) == 0
                && CM_Get_DevNode_Status(out _, out uint problem, node, 0) == 0 && problem == disabled);
        }
    }

    /// <summary>The user has allowed it.</summary>
    public bool Allowed => _allowed;
    /// <summary>Windows did not do it the last time.</summary>
    public bool Failed => _failed;

    public void Recheck()
    {
        _tasks = File.Exists(Installed) && TasksExist(); // an earlier version used pnputil, which could leave a camera unusable
        _allowed = _tasks && CameraFeeder.Installed;
    }

    private static bool TasksExist() => Run("schtasks.exe", "/query", "/tn", TaskFolder + Off) == 0 && Run("schtasks.exe", "/query", "/tn", TaskFolder + On) == 0;

    /// <summary>A program holds the real camera open, so Windows did not turn it off.</summary>
    public bool Busy => _busy;

    public void Set(bool off)
    {
        lock (_gate)
        {
            _failed = false;
            _busy = false;
            if (!_tasks || IsOff == off) return;
            var time = Stopwatch.StartNew();
            int answer = Run("schtasks.exe", "/run", "/tn", TaskFolder + (off ? Off : On));
            while (answer == 0 && IsOff != off && time.Elapsed.TotalSeconds < 5) Thread.Sleep(50);
            _busy = off && !IsOff;
            _failed = !off && IsOff;
            Log.Write($"Camera {(off ? "off" : "on")}: {(_failed || _busy ? $"did not work (answer {answer}{(_busy ? ", in use by a program" : "")})" : $"done in {time.ElapsedMilliseconds} ms")}");
        }
    }

    /// <summary>Asks Windows for administrator rights once. False when the user said no.</summary>
    public static bool Allow()
    {
        string user = $"{Environment.UserDomainName}\\{Environment.UserName}".Replace("'", "''");
        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $who = New-ScheduledTaskPrincipal -UserId '{{user}}' -LogonType S4U -RunLevel Highest
            $how = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            foreach ($t in @(@('{{Off}}', '--off'), @('{{On}}', '--on'))) {
                $do = New-ScheduledTaskAction -Execute "$env:ProgramFiles\MultiMic\MultiMic.Camera.exe" -Argument $t[1]
                Register-ScheduledTask -TaskPath '{{TaskFolder}}' -TaskName $t[0] -Action $do -Principal $who -Settings $how -Force | Out-Null
            }
            """;
        // First the files: they go to Program Files, where only an administrator can change them.
        script = $"& '{CameraFeeder.Program.Replace("'", "''")}' --install\nif ($LASTEXITCODE) {{ exit $LASTEXITCODE }}\n" + script;
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)))
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(60_000);
            return p is { HasExited: true, ExitCode: 0 };
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // the user said no
    }

    private static int Run(string program, params string[] args)
    {
        try
        {
            using Process p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.OutputDataReceived += (_, _) => { };
            p.ErrorDataReceived += (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p.WaitForExit(10_000) ? p.ExitCode : -1;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Write($"{program}: {ex.Message}"); return -1; }
    }

    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);
    [LibraryImport("cfgmgr32", StringMarshalling = StringMarshalling.Utf16)] private static partial int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [LibraryImport("cfgmgr32")] private static partial int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
}
