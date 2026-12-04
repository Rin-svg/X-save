using System;
using System.Collections.Generic;
using System.Text;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HyperFetch.Media;

public sealed record MediaProgress(double Percent, double SpeedBytesPerSecond, TimeSpan? Eta, string? StatusText);

public sealed class YtDlpMediaEngine
{
    private static readonly string ToolsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");
    private static readonly string YtDlp = Path.Combine(ToolsDir, "yt-dlp.exe");
    private static readonly string FfmpegDir = ToolsDir;

    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static bool _ready;

    public async Task EnsureToolsAsync(CancellationToken ct = default)
    {
        if (_ready && File.Exists(YtDlp)) return;

        await InitLock.WaitAsync(ct);
        try
        {
            if (_ready && File.Exists(YtDlp)) return;
            Directory.CreateDirectory(ToolsDir);

            if (!File.Exists(YtDlp))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
                var data = await http.GetByteArrayAsync(
                    "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", ct);
                await File.WriteAllBytesAsync(YtDlp, data, ct);
            }
            _ready = true;
        }
        finally { InitLock.Release(); }
    }

    public async Task UpdateAsync(CancellationToken ct = default)
    {
        await EnsureToolsAsync(ct);
        await RunProcessAsync(YtDlp, "-U", null, ct);
    }

    public async Task<string> DownloadAsync(
        string url,
        string destinationDir,
        string quality = "best",          // best | 1080p | 720p | 480p
        bool audioOnly = false,           // true = MP3 320 kbps
        IProgress<MediaProgress>? progress = null,
        CancellationToken ct = default)
    {
        await EnsureToolsAsync(ct);
        Directory.CreateDirectory(destinationDir);

        var output = Path.Combine(destinationDir, "%(title)s.%(ext)s");
        var args = new System.Text.StringBuilder();
        args.Append("-o \"").Append(output).Append("\" ");
        args.Append("--no-playlist --newline --progress --no-mtime ");
        args.Append("--ffmpeg-location \"").Append(FfmpegDir).Append("\" ");

        if (audioOnly)
        {
            args.Append("-x --audio-format mp3 --audio-quality 0 --embed-thumbnail --embed-metadata ");
        }
        else
        {
            var fmt = quality switch
            {
                "1080p" => "bestvideo[height<=1080]+bestaudio/best[height<=1080]",
                "720p" => "bestvideo[height<=720]+bestaudio/best[height<=720]",
                "480p" => "bestvideo[height<=480]+bestaudio/best[height<=480]",
                _ => "bestvideo+bestaudio/best"
            };
            args.Append("-f \"").Append(fmt).Append("\" --merge-output-format mp4 ");
        }

        args.Append('"').Append(url).Append('"');

        var psi = new ProcessStartInfo
        {
            FileName = YtDlp,
            Arguments = args.ToString(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = destinationDir
        };

        using var proc = new Process { StartInfo = psi };
        var tcs = new TaskCompletionSource<int>();

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            ParseProgress(e.Data, progress);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            ParseProgress(e.Data, progress);
        };
        proc.Exited += (_, _) => tcs.TrySetResult(proc.ExitCode);

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var reg = ct.Register(() => { try { proc.Kill(true); } catch { } });

        var code = await tcs.Task;
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (code != 0) throw new InvalidOperationException($"yt-dlp a échoué (code {code})");

        // Retourne le fichier le plus récent
        var file = new DirectoryInfo(destinationDir)
            .GetFiles()
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName
            ?? throw new FileNotFoundException("Fichier de sortie introuvable");

        // Validation rapide
        if (!await ValidateAsync(file, ct))
            throw new InvalidOperationException("Validation ffprobe échouée");

        return file;
    }

    private static void ParseProgress(string line, IProgress<MediaProgress>? progress)
    {
        // [download]  12.3% of 45.67MiB at 1.23MiB/s ETA 00:28
        var m = Regex.Match(line,
            @"\[download\]\s+(\d+\.?\d*)%.*?of\s+([\d\.]+)(\w+).*?at\s+([\d\.]+)(\w+/s).*?ETA\s+(\S+)");
        if (!m.Success) return;

        double pct = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        progress?.Report(new MediaProgress(pct, 0, null, line.Trim()));
    }

    private static async Task<bool> ValidateAsync(string file, CancellationToken ct)
    {
        var ffprobe = Path.Combine(ToolsDir, "ffprobe.exe");
        if (!File.Exists(ffprobe)) return true; // skip si absent

        var psi = new ProcessStartInfo
        {
            FileName = ffprobe,
            Arguments = $"-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"{file}\"",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        var output = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return p.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);
    }

    private static async Task RunProcessAsync(string file, string args, IProgress<MediaProgress>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        await p.WaitForExitAsync(ct);
    }
}
