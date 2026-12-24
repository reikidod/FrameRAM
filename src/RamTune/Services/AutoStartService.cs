using System.Diagnostics;
using System.Security.Principal;

namespace RamTune.Services;

/// <summary>
/// РђРІС‚РѕР·Р°РїСѓСЃРє С‡РµСЂРµР· РџР»Р°РЅРёСЂРѕРІС‰РёРє Р·Р°РґР°РЅРёР№ СЃ РЅР°РёРІС‹СЃС€РёРјРё РїСЂР°РІР°РјРё: РїСЂРё РІС…РѕРґРµ РІ Windows
/// FrameRAM СЃС‚Р°СЂС‚СѓРµС‚ СЃРІС‘СЂРЅСѓС‚С‹Рј РІ С‚СЂРµР№ Рё РЅРµ РїРѕРєР°Р·С‹РІР°РµС‚ Р·Р°РїСЂРѕСЃ UAC.
/// </summary>
public static class AutoStartService
{
    private const string TaskName = "FrameRAM Autopilot";
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int TaskRunLevelHighest = 1;
    private const int TaskTriggerLogon = 9;
    private const int TaskActionExec = 0;
    private const int TaskInstancesIgnoreNew = 2;

    public static string ExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && !Path.GetFileName(path).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                return path;
            var main = Process.GetCurrentProcess().MainModule?.FileName;
            return main ?? Path.Combine(AppContext.BaseDirectory, "FrameRAM.exe");
        }
    }

    public static bool IsTaskRegistered(out bool enabled)
    {
        enabled = false;
        try
        {
            dynamic? scheduler = CreateScheduler();
            if (scheduler == null) return false;
            dynamic folder = scheduler.GetFolder("\\");
            dynamic task = folder.GetTask(TaskName);
            enabled = task.Enabled;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool GetEnabledAndRepair(string exePath, out string error)
    {
        error = string.Empty;
        if (!IsTaskRegistered(out var enabled) || !enabled)
            return false;
        SetEnabled(true, out error, exePath);
        return true;
    }

    public static bool SetEnabled(bool enabled, out string error, string? exePath = null)
    {
        error = string.Empty;
        try
        {
            if (!IsAdministrator())
            {
                error = "С‚СЂРµР±СѓСЋС‚СЃСЏ РїСЂР°РІР° Р°РґРјРёРЅРёСЃС‚СЂР°С‚РѕСЂР°";
                return false;
            }

            dynamic? scheduler = CreateScheduler();
            if (scheduler == null)
            {
                error = "РџР»Р°РЅРёСЂРѕРІС‰РёРє Р·Р°РґР°РЅРёР№ РЅРµРґРѕСЃС‚СѓРїРµРЅ";
                return false;
            }
            dynamic folder = scheduler.GetFolder("\\");

            if (!enabled)
            {
                try { folder.DeleteTask(TaskName, 0); } catch { /* Р·Р°РґР°С‡Рё РµС‰С‘ РЅРµС‚ */ }
                return true;
            }

            string path = exePath ?? ExecutablePath;
            dynamic definition = scheduler.NewTask(0);
            definition.RegistrationInfo.Description = "FrameRAM вЂ” РёРіСЂРѕРІРѕР№ Р°РІС‚РѕРїРёР»РѕС‚ РїР°РјСЏС‚Рё. Р—Р°РїСѓСЃРєР°РµС‚СЃСЏ СЃРІС‘СЂРЅСѓС‚С‹Рј РІ С‚СЂРµР№.";
            definition.Principal.RunLevel = TaskRunLevelHighest;
            definition.Principal.LogonType = TaskLogonInteractiveToken;
            definition.Settings.Enabled = true;
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.MultipleInstances = TaskInstancesIgnoreNew;
            definition.Settings.StartWhenAvailable = true;

            dynamic trigger = definition.Triggers.Create(TaskTriggerLogon);
            trigger.UserId = WindowsIdentity.GetCurrent().Name;

            dynamic action = definition.Actions.Create(TaskActionExec);
            action.Path = path;
            action.Arguments = "--minimized";
            action.WorkingDirectory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;

            folder.RegisterTaskDefinition(TaskName, definition, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static dynamic? CreateScheduler()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service");
        if (type == null) return null;
        dynamic scheduler = Activator.CreateInstance(type)!;
        scheduler.Connect();
        return scheduler;
    }

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}

