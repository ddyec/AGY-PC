using System.Security.Principal;
using System.Text.RegularExpressions;

namespace AGY.PC.Core;

public static class WindowsSecurity {
    private static readonly (string Label, Regex Pattern)[] DangerRules = [
        ("磁盘与分区操作", new Regex(@"\b(diskpart|format(\.com)?|bcdedit|vssadmin|wbadmin|cipher\s+/w|chkdsk\s+[^\n]*/f|sfc\s+/scannow|dism(\.exe)?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("注册表修改", new Regex(@"\breg(\.exe)?\s+(add|delete|import|restore|unload)\b|(Set-ItemProperty|New-ItemProperty|Remove-ItemProperty|Remove-Item|New-Item)\b[^\n]*(HKLM:|HKCU:|HKCR:|Registry::)", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("系统服务与驱动控制", new Regex(@"\bsc(\.exe)?\s+(delete|stop|config|create|failure)\b|\b(Stop-Service|Set-Service|Remove-Service|New-Service|pnputil)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("防火墙与安全策略修改", new Regex(@"\bnetsh\s+advfirewall\b|\b(Set-MpPreference|Add-MpPreference|Remove-MpPreference|secedit|auditpol)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("账户与权限修改", new Regex(@"\bnet(\.exe)?\s+(user|localgroup)\b|\b(icacls|takeown|Set-Acl)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("计划任务修改", new Regex(@"\bschtasks(\.exe)?\s+/(create|delete|change)\b|\b(Register-ScheduledTask|Unregister-ScheduledTask)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("系统关机或重启", new Regex(@"\b(shutdown(\.exe)?|Restart-Computer|Stop-Computer)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("提权或绕过执行策略", new Regex(@"Start-Process\b[^\n]*-Verb\s+RunAs|\bSet-ExecutionPolicy\b|-(EncodedCommand|enc)\s+[A-Za-z0-9+/=]{12,}", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("系统级软件安装/卸载", new Regex(@"\b(msiexec(\.exe)?|wusa(\.exe)?)\b|\b(winget|choco)\s+(install|upgrade|uninstall)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        ("高危递归删除", new Regex(@"((Remove-Item|ri|del|erase|rd|rmdir|rm)\b[^\n]*(-Recurse|-Force|/s\b|/q\b|-rf\b)[^\n]*([A-Za-z]:\\(Windows|Program Files|ProgramData|Users|\s|$)|\$env:SystemRoot|\$env:WINDIR|HKLM:|HKCU:))", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    ];

    public static bool IsElevated() {
        if (!OperatingSystem.IsWindows()) return false;
        try {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        } catch {
            return false;
        }
    }

    public static string[] ClassifyDangerousCommand(string? command) {
        if (string.IsNullOrWhiteSpace(command)) return [];
        var risks = new List<string>();
        foreach (var (label, pattern) in DangerRules) {
            if (pattern.IsMatch(command)) risks.Add(label);
        }
        return [..risks];
    }
}
