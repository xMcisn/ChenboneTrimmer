using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VideoTrimmer.Services
{
    public enum TrimMode
    {
        /// <summary>Stream copy. Bit-for-bit identical quality; start snaps to the nearest keyframe at or before Start.</summary>
        Lossless,
        /// <summary>Re-encodes video at visually lossless settings for an exact start frame. Audio/subtitles are still copied.</summary>
        FrameAccurate
    }

    public sealed record VideoInfo(TimeSpan Duration, string VideoCodec, double FrameRate);

    public enum OutputSize { Original, P720, P480 }

    public sealed class FfmpegTrimmer
    {
        private static readonly Regex DurationRegex = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        private static readonly Regex TimeRegex = new(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        private static readonly Regex VideoCodecRegex = new(@"Stream #\d+:\d+.*?: Video: (\w+)", RegexOptions.Compiled);
        private static readonly Regex FpsRegex = new(@"Video: [^\r\n]*?, (\d+(?:\.\d+)?) (?:fps|tbr)", RegexOptions.Compiled);

        public string FfmpegPath { get; }

        public FfmpegTrimmer(string ffmpegPath) { FfmpegPath = ffmpegPath; }

        public static string? Locate()
        {
            string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(local)) return local;

            string? pathVar = Environment.GetEnvironmentVariable("PATH");
            if (pathVar == null) return null;

            foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        public async Task<VideoInfo> ProbeAsync(string input, CancellationToken ct)
        {
            // "ffmpeg -i file" with no output exits with code 1 but prints the stream info we need to stderr.
            using Process process = Start(new[] { "-hide_banner", "-i", input });
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync(ct);
            string text = await stderr;
            await stdout;

            Match duration = DurationRegex.Match(text);
            if (!duration.Success) throw new InvalidOperationException("Could not read the video's duration.\n\n" + Tail(text, 1200));

            Match codec = VideoCodecRegex.Match(text);
            if (!codec.Success) throw new InvalidOperationException("No video stream was found in this file.");

            double fps = 30;
            Match fpsMatch = FpsRegex.Match(text);
            if (fpsMatch.Success && double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && parsed > 0 && parsed <= 1000) fps = parsed;

            return new VideoInfo(ParseHms(duration), codec.Groups[1].Value, fps);
        }

        public async Task TrimAsync(string input, string output, TimeSpan start, TimeSpan end, TrimMode mode, OutputSize size, string sourceVideoCodec, IProgress<double>? progress, CancellationToken ct)
        {
            if (start < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(start));
            if (end <= start) throw new ArgumentException("End time must be after start time.");

            TimeSpan length = end - start;
            List<string> args = size == OutputSize.Original ? BuildArguments(input, output, start, length, mode, sourceVideoCodec) : 
                BuildResizedArguments(input, output, start, length, size == OutputSize.P720 ? 720 : 480);

            using Process process = Start(args);
            var log = new StringBuilder();

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (log) log.AppendLine(e.Data);

                Match m = TimeRegex.Match(e.Data);
                if (m.Success && length.TotalSeconds > 0) progress?.Report(Math.Clamp(ParseHms(m).TotalSeconds / length.TotalSeconds, 0, 1));
            };
            process.OutputDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();

            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); process.WaitForExit(2000); } catch { }
                TryDelete(output);
                throw;
            }

            if (process.ExitCode != 0)
            {
                TryDelete(output);
                string text;
                lock (log) text = log.ToString();
                throw new InvalidOperationException("ffmpeg failed to trim the video.\n\n" + Tail(text, 1500));
            }

            progress?.Report(1);
        }

        // Discord-friendly: H.264 + AAC in MP4. Shorter side scaled to 'height' (never upscaled), aspect kept, even dimensions, exact cut.
        private static List<string> BuildResizedArguments(string input, string output, TimeSpan start, TimeSpan length, int height)
        {
            string scale = $"scale='if(gte(iw,ih),-2,trunc(min({height},iw)/2)*2)':'if(gte(iw,ih),trunc(min({height},ih)/2)*2,-2)'";
            return new List<string> { "-hide_banner", "-y", "-ss", Seconds(start), "-i", input, "-t", Seconds(length), "-map", "0:v:0", "-map", "0:a:0?", "-vf", scale, "-c:v", "libx264", "-crf", "20", "-preset", "medium", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", output };
        }

        private static List<string> BuildArguments(string input, string output, TimeSpan start, TimeSpan length, TrimMode mode, string codec)
        {
            string ext = Path.GetExtension(output).ToLowerInvariant();

            // -ss before -i = fast input seek. -map keeps every video, audio and subtitle track.
            var args = new List<string> { "-hide_banner", "-y", "-ss", Seconds(start), "-i", input, "-t", Seconds(length), "-map", "0:v?", "-map", "0:a?", "-map", "0:s?", "-map_metadata", "0" };

            if (mode == TrimMode.Lossless)
            {
                args.AddRange(new[] { "-c", "copy", "-avoid_negative_ts", "make_zero" });
            }
            else
            {
                args.AddRange(VideoEncoderArgs(codec, ext));
                args.AddRange(new[] { "-c:a", "copy", "-c:s", "copy" });
            }

            if (ext is ".mp4" or ".m4v" or ".mov") args.AddRange(new[] { "-movflags", "+faststart" });

            args.Add(output);
            return args;
        }

        // Keeps the same codec family as the source where practical, at visually lossless settings.
        private static string[] VideoEncoderArgs(string codec, string ext)
        {
            if (ext == ".webm" || codec == "vp9" || codec == "vp8") return new[] { "-c:v", "libvpx-vp9", "-crf", "18", "-b:v", "0", "-row-mt", "1" };
            if (ext is ".mpg" or ".mpeg" or ".vob" || codec == "mpeg2video") return new[] { "-c:v", "mpeg2video", "-q:v", "2" };
            if (codec == "hevc")
            {
                var hevc = new List<string> { "-c:v", "libx265", "-crf", "18", "-preset", "slow" };
                if (ext is ".mp4" or ".m4v" or ".mov") hevc.AddRange(new[] { "-tag:v", "hvc1" });
                return hevc.ToArray();
            }
            return new[] { "-c:v", "libx264", "-crf", "16", "-preset", "slow" };
        }

        private Process Start(IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(FfmpegPath) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true, CreateNoWindow = true, StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8 };
            foreach (string a in args) psi.ArgumentList.Add(a);
            return Process.Start(psi) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        }

        private static TimeSpan ParseHms(Match m)
        {
            int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int min = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            double s = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            return TimeSpan.FromHours(h) + TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(s);
        }

        private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);

        private static string Tail(string text, int max) => text.Length <= max ? text : "..." + text[^max..];

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
