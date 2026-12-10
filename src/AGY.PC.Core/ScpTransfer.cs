using System.Diagnostics;
using System.Text.Json;

namespace AGY.PC.Core;

public sealed record ScpSettings(
    bool Enabled = false,
    string Host = "",
    int Port = 22,
    string Username = "",
    string IdentityFile = "",
    int ThresholdMB = 25) {
    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(Username) && Port is > 0 and <= 65535;
    public long ThresholdBytes => Math.Max(1, ThresholdMB) * 1024L * 1024L;
}

public sealed record ScpManifestEntry(string Relative, string RemotePath, long Size);
public sealed record ScpManifest(int Version, long ThresholdBytes, ScpManifestEntry[] Files);

public static class ScpTransfer {
    public const string ManifestFileName = ".agy-scp-manifest.json";

    public static string? FindScpExecutable() {
        if (OperatingSystem.IsWindows()) {
            var sysOpenSsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "scp.exe");
            if (File.Exists(sysOpenSsh)) return sysOpenSsh;
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var exeName = OperatingSystem.IsWindows() ? "scp.exe" : "scp";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
            try {
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate)) return candidate;
            } catch { }
        }
        return null;
    }

    public static bool IsAvailable() => FindScpExecutable() is not null;

    public static async Task CopyFromServerAsync(ScpSettings config, string remotePath, string localPath, CancellationToken ct) {
        if (!config.IsConfigured) throw new InvalidOperationException("SCP 未配置，无法执行大文件直传。");
        var scp = FindScpExecutable() ?? throw new InvalidOperationException("未在本机找到 OpenSSH scp 客户端。");
        if (string.IsNullOrWhiteSpace(remotePath) || remotePath.Contains('\0') || remotePath.Contains('\n') || remotePath.Contains('\r'))
            throw new InvalidOperationException("远端 SCP 路径无效。");
        var parent = Path.GetDirectoryName(Path.GetFullPath(localPath));
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var tempPath = localPath + "." + Guid.NewGuid().ToString("N") + ".scp.part";
        try {
            var remoteSpec = $"{config.Username.Trim()}@{config.Host.Trim()}:{QuoteRemote(remotePath)}";
            await RunScpAsync(scp, config, [remoteSpec, tempPath], ct).ConfigureAwait(false);
            File.Move(tempPath, localPath, true);
        } finally {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    public static async Task CopyToServerAsync(ScpSettings config, string localPath, string remotePath, CancellationToken ct) {
        if (!config.IsConfigured) throw new InvalidOperationException("SCP 未配置，无法执行大文件直传。");
        var scp = FindScpExecutable() ?? throw new InvalidOperationException("未在本机找到 OpenSSH scp 客户端。");
        if (!File.Exists(localPath)) throw new FileNotFoundException("本地文件不存在。", localPath);
        if (string.IsNullOrWhiteSpace(remotePath) || remotePath.Contains('\0') || remotePath.Contains('\n') || remotePath.Contains('\r'))
            throw new InvalidOperationException("远端 SCP 路径无效。");
        var remoteSpec = $"{config.Username.Trim()}@{config.Host.Trim()}:{QuoteRemote(remotePath)}";
        await RunScpAsync(scp, config, [localPath, remoteSpec], ct).ConfigureAwait(false);
    }

    public static async Task<int> SyncManifestFilesAsync(ScpSettings config, string workDir, Action<string>? onProgress, CancellationToken ct) {
        var manifestPath = Path.Combine(workDir, ManifestFileName);
        if (!File.Exists(manifestPath)) return 0;
        var raw = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<ScpManifest>(raw, Wire.Json);
        try { File.Delete(manifestPath); } catch { }
        if (manifest?.Files is not { Length: > 0 }) return 0;
        if (!config.IsConfigured)
            throw new InvalidOperationException($"项目包含 {manifest.Files.Length} 个超过 {config.ThresholdMB} MiB 的大文件，请在设置中配置 SCP 直传或关闭大文件分流。");
        int copied = 0;
        foreach (var entry in manifest.Files) {
            ct.ThrowIfCancellationRequested();
            var target = HybridBuild.ConfinedPath(entry.Relative, workDir);
            onProgress?.Invoke($"[SCP] 正在对拷大文件 ({copied + 1}/{manifest.Files.Length})：{entry.Relative} ({entry.Size / (1024.0 * 1024.0):F1} MiB)");
            await CopyFromServerAsync(config, entry.RemotePath, target, ct).ConfigureAwait(false);
            copied++;
        }
        return copied;
    }

    private static string QuoteRemote(string remotePath) =>
        "'" + remotePath.Replace("'", "'\\''") + "'";

    private static async Task RunScpAsync(string scpExe, ScpSettings config, string[] endpoints, CancellationToken ct) {
        var psi = new ProcessStartInfo {
            FileName = scpExe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add("-B");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("BatchMode=yes");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("StrictHostKeyChecking=accept-new");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ConnectTimeout=15");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ServerAliveInterval=15");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ServerAliveCountMax=4");
        psi.ArgumentList.Add("-P"); psi.ArgumentList.Add(config.Port.ToString());
        if (!string.IsNullOrWhiteSpace(config.IdentityFile)) {
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(config.IdentityFile.Trim());
        }
        foreach (var ep in endpoints) psi.ArgumentList.Add(ep);

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new IOException("无法启动 scp 进程。");
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        try {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }
        var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
        _ = await stdoutTask.ConfigureAwait(false);
        if (process.ExitCode != 0) {
            throw new IOException($"SCP 传输失败（退出码 {process.ExitCode}）：{(string.IsNullOrEmpty(stderr) ? "请检查 SSH 主机、端口、用户名与免密密钥配置。" : stderr)}");
        }
    }
}
