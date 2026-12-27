# Video Trimmer (WPF, .NET 8)

Open any video, pick a Start and End, and save a trimmed copy in the same container/format.

## Setup
1. Download a Windows build of ffmpeg (e.g. from https://ffmpeg.org/download.html).
2. Either put `ffmpeg.exe` in an `ffmpeg\` folder next to `VideoTrimmer.csproj` (it is copied to the output on build),
   or add ffmpeg's `bin` folder to PATH.
3. `dotnet run` (or open the .csproj in Visual Studio and press F5).

## Modes
- **Lossless (default)** – `-c copy`. Video/audio/subtitle streams are copied bit-for-bit, so quality is identical
  and it finishes in seconds. The cut starts on the keyframe at or before your Start time, so the clip may begin
  a fraction of a second early.
- **Frame-accurate** – video is re-encoded (H.264 CRF 16, HEVC CRF 18 for HEVC sources, VP9 for WebM, MPEG-2 q2 for MPG),
  audio and subtitles are still copied. Exact start frame, visually lossless, but slower and not bit-identical.

## Notes
- Output keeps the source's extension, so all streams can be copied without conversion.
- Preview uses WPF MediaElement (Windows Media Foundation). If a format can't be previewed, trimming still works;
  use the timeline or type times (`hh:mm:ss.fff`, `mm:ss`, or seconds).
