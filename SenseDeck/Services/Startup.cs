using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace SenseDeck.Services;

/// <summary>
/// Starting with Windows: a scheduled task "SenseDeck" that runs "SenseDeck.exe --tray" at logon with the highest rights (so there's
/// no UAC prompt every time and the CPU sensors work). Making or removing it needs admin rights. The task never times out and runs on
/// battery too (a plain schtasks /Create would stop it after 3 days and skip it on battery).
/// </summary>
internal static class Startup
{
    private const string TaskName = "SenseDeck";

    public static bool IsOn => Schtasks($"/Query /TN \"{TaskName}\"", out _) == 0;

    /// <summary>Makes or removes the task; the error text when it failed.</summary>
    public static string? Set(bool on, string exe)
    {
        if (!on) return Schtasks($"/Delete /TN \"{TaskName}\" /F", out var o) == 0 || !IsOn ? null : o;
        var xml = Path.Combine(Path.GetTempPath(), "SenseDeck-task.xml");
        try
        {
            File.WriteAllText(xml, Xml(exe, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
            return Schtasks($"/Create /TN \"{TaskName}\" /XML \"{xml}\" /F", out var output) == 0 ? null : output;
        }
        catch (Exception e)
        {
            Log.Write(e, "Startup task");
            return e.Message;
        }
        finally { try { File.Delete(xml); } catch { } }
    }

    /// <summary>The task, as Task Scheduler's XML.</summary>
    public static string Xml(string exe, string user) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Starts SenseDeck in the tray when you sign in.</Description></RegistrationInfo>
          <Triggers>
            <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT10S</Delay></LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>6</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec>
          </Actions>
        </Task>
        """;

    private static int Schtasks(string args, out string output)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            var err = p.StandardError.ReadToEndAsync();
            var std = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15000);
            output = (std + err.Result).Trim();
            return p.ExitCode;
        }
        catch (Exception e)
        {
            output = e.Message;
            return -1;
        }
    }
}
