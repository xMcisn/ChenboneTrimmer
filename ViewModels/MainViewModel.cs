using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using VideoTrimmer.Services;

namespace VideoTrimmer.ViewModels
{
    public sealed class MainViewModel : INotifyPropertyChanged
    {
        private readonly FfmpegTrimmer _trimmer;
        private readonly IDialogService _dialogs;
        private CancellationTokenSource? _cts;

        private string? _inputPath;
        private string _videoCodec = "";
        private Uri? _mediaSource;
        private TimeSpan _duration, _startTime, _endTime, _currentPosition;
        private double _frameDuration = 1.0 / 30;
        private string _startInput = Format(TimeSpan.Zero), _endInput = Format(TimeSpan.Zero);
        private bool _startInputEdited, _endInputEdited;
        private TrimMode _mode = TrimMode.Lossless;
        private double _progress;
        private string _status = "Open a video to begin.";
        private bool _isBusy;
        private OutputSize _outputSize = OutputSize.Original;

        public MainViewModel(FfmpegTrimmer trimmer, IDialogService dialogs)
        {
            _trimmer = trimmer;
            _dialogs = dialogs;

            OpenCommand = new RelayCommand(async _ => await OpenAsync(), _ => !IsBusy);
            SetStartCommand = new RelayCommand(_ => SetStart(), _ => HasVideo && !IsBusy);
            SetEndCommand = new RelayCommand(_ => SetEnd(), _ => HasVideo && !IsBusy);
            TrimCommand = new RelayCommand(async _ => await TrimAsync(), _ => HasVideo && !IsBusy && EndTime > StartTime);
            CancelCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy && _cts != null);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Asks the view to move the preview/playhead (used when a typed time is applied).</summary>
        public event Action<TimeSpan>? SeekRequested;

        public ICommand OpenCommand { get; }
        public ICommand SetStartCommand { get; }
        public ICommand SetEndCommand { get; }
        public ICommand TrimCommand { get; }
        public ICommand CancelCommand { get; }

        public string? InputPath { get => _inputPath; private set { _inputPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasVideo)); } }
        public bool HasVideo => _inputPath != null;
        public Uri? MediaSource { get => _mediaSource; private set { _mediaSource = value; OnPropertyChanged(); } }

        public TimeSpan Duration
        {
            get => _duration;
            private set { _duration = value; OnPropertyChanged(); OnPropertyChanged(nameof(DurationSeconds)); OnPropertyChanged(nameof(PositionText)); }
        }
        public double DurationSeconds => _duration.TotalSeconds;

        /// <summary>Length of one frame in seconds. Used for frame stepping, snapping and the minimum Start/End gap.</summary>
        public double FrameDuration { get => _frameDuration; private set { _frameDuration = value; OnPropertyChanged(); } }
        private TimeSpan MinGap => TimeSpan.FromSeconds(_frameDuration);

        public TimeSpan StartTime => _startTime;
        public TimeSpan EndTime => _endTime;

        // Bound two-way to the timeline handles. The control already keeps them apart; we clamp again for safety.
        public double StartSeconds { get => _startTime.TotalSeconds; set => ApplyStart(TimeSpan.FromSeconds(value)); }
        public double EndSeconds { get => _endTime.TotalSeconds; set => ApplyEnd(TimeSpan.FromSeconds(value)); }

        // Text boxes: typing marks the box as edited; Set Start/Set End (or Enter) then applies the typed time.
        public string StartInput { get => _startInput; set { _startInput = value; _startInputEdited = true; OnPropertyChanged(); } }
        public string EndInput { get => _endInput; set { _endInput = value; _endInputEdited = true; OnPropertyChanged(); } }

        public string ClipLengthText => "Clip length: " + Format(_endTime - _startTime);

        public TimeSpan CurrentPosition { get => _currentPosition; set { _currentPosition = value; OnPropertyChanged(); OnPropertyChanged(nameof(PositionText)); } }
        public string PositionText => $"{Format(_currentPosition)} / {Format(_duration)}";

        public bool IsLossless { get => _mode == TrimMode.Lossless; set { if (value) SetMode(TrimMode.Lossless); } }
        public bool IsFrameAccurate { get => _mode == TrimMode.FrameAccurate; set { if (value) SetMode(TrimMode.FrameAccurate); } }

        public double Progress { get => _progress; private set { _progress = value; OnPropertyChanged(); } }
        public string Status { get => _status; set { _status = value; OnPropertyChanged(); } }

        public bool IsBusy
        {
            get => _isBusy;
            private set { _isBusy = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsIdle)); CommandManager.InvalidateRequerySuggested(); }
        }
        public bool IsIdle => !_isBusy;

        // Set Start: if a time was typed, use it; otherwise use the playhead.
        private void SetStart()
        {
            bool typed = _startInputEdited;
            if (!TryGetRequestedTime(typed, _startInput, out TimeSpan t)) return;

            if (t > _duration) { RejectStart($"Start can't be past the end of the video ({Format(_duration)})."); return; }
            if (t > _endTime - MinGap) { RejectStart($"Start must be before End ({Format(_endTime)})."); return; }

            ApplyStart(t);
            Status = $"Start set to {Format(_startTime)}";
            if (typed) SeekRequested?.Invoke(_startTime);
        }

        // Set End: if a time was typed, use it; otherwise use the playhead.
        private void SetEnd()
        {
            bool typed = _endInputEdited;
            if (!TryGetRequestedTime(typed, _endInput, out TimeSpan t)) return;

            if (t > _duration) { RejectEnd($"End can't be past the end of the video ({Format(_duration)})."); return; }
            if (t < _startTime + MinGap) { RejectEnd($"End must be after Start ({Format(_startTime)})."); return; }

            ApplyEnd(t);
            Status = $"End set to {Format(_endTime)}";
            if (typed) SeekRequested?.Invoke(_endTime);
        }

        public bool IsOriginalSize { get => _outputSize == OutputSize.Original; set { if (value) SetOutputSize(OutputSize.Original); } }
        public bool Is720p { get => _outputSize == OutputSize.P720; set { if (value) SetOutputSize(OutputSize.P720); } }
        public bool Is480p { get => _outputSize == OutputSize.P480; set { if (value) SetOutputSize(OutputSize.P480); } }

        private void SetOutputSize(OutputSize size)
        {
            _outputSize = size;
            OnPropertyChanged(nameof(IsOriginalSize));
            OnPropertyChanged(nameof(Is720p));
            OnPropertyChanged(nameof(Is480p));
        }

        private bool TryGetRequestedTime(bool typed, string input, out TimeSpan time)
        {
            time = _currentPosition;
            if (!typed) return true;
            if (TryParseTime(input, out time)) return true;

            Status = $"\"{input}\" isn't a valid time. Use hh:mm:ss.fff, mm:ss or seconds.";
            return false;
        }

        private void RejectStart(string message) { Status = message; ResetStartInput(); }
        private void RejectEnd(string message) { Status = message; ResetEndInput(); }

        private void ApplyStart(TimeSpan t)
        {
            TimeSpan max = _endTime - MinGap;
            if (max < TimeSpan.Zero) max = TimeSpan.Zero;
            _startTime = t < TimeSpan.Zero ? TimeSpan.Zero : t > max ? max : t;
            OnPropertyChanged(nameof(StartTime));
            OnPropertyChanged(nameof(StartSeconds));
            OnPropertyChanged(nameof(ClipLengthText));
            ResetStartInput();
        }

        private void ApplyEnd(TimeSpan t)
        {
            TimeSpan min = _startTime + MinGap;
            if (min > _duration) min = _duration;
            _endTime = t > _duration ? _duration : t < min ? min : t;
            OnPropertyChanged(nameof(EndTime));
            OnPropertyChanged(nameof(EndSeconds));
            OnPropertyChanged(nameof(ClipLengthText));
            ResetEndInput();
        }

        private void ResetStartInput() { _startInput = Format(_startTime); _startInputEdited = false; OnPropertyChanged(nameof(StartInput)); }
        private void ResetEndInput() { _endInput = Format(_endTime); _endInputEdited = false; OnPropertyChanged(nameof(EndInput)); }

        private void ResetRange(TimeSpan duration)
        {
            Duration = duration;
            _startTime = TimeSpan.Zero;
            _endTime = duration;
            OnPropertyChanged(nameof(StartTime));
            OnPropertyChanged(nameof(StartSeconds));
            OnPropertyChanged(nameof(EndTime));
            OnPropertyChanged(nameof(EndSeconds));
            OnPropertyChanged(nameof(ClipLengthText));
            ResetStartInput();
            ResetEndInput();
        }

        private async Task OpenAsync()
        {
            string? path = _dialogs.OpenVideo();
            if (path == null) return;

            IsBusy = true;
            Status = "Reading video info...";
            try
            {
                VideoInfo info = await _trimmer.ProbeAsync(path, CancellationToken.None);
                InputPath = path;
                _videoCodec = info.VideoCodec;
                FrameDuration = 1.0 / info.FrameRate;
                ResetRange(info.Duration);
                CurrentPosition = TimeSpan.Zero;
                Progress = 0;
                MediaSource = new Uri(path);
                Status = $"Loaded {Path.GetFileName(path)}  ({info.VideoCodec}, {info.FrameRate.ToString("0.###", CultureInfo.InvariantCulture)} fps, {Format(info.Duration)})";
            }
            catch (Exception ex)
            {
                Status = "Could not open video.";
                _dialogs.ShowError(ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task TrimAsync()
        {
            if (_inputPath == null) return;

            bool resized = _outputSize != OutputSize.Original;
            string ext = resized ? ".mp4" : Path.GetExtension(_inputPath);
            string suffix = _outputSize switch { OutputSize.P720 => "_720p", OutputSize.P480 => "_480p", _ => "_trimmed" };
            string suggested = Path.Combine(Path.GetDirectoryName(_inputPath) ?? "", $"{Path.GetFileNameWithoutExtension(_inputPath)}{suffix}{ext}");
            string? output = _dialogs.SaveVideo(suggested, ext);
            if (output == null) return;

            if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(_inputPath), StringComparison.OrdinalIgnoreCase))
            {
                _dialogs.ShowError("Choose a different file name. The original video can't be overwritten while it is being read.");
                return;
            }

            _cts = new CancellationTokenSource();
            IsBusy = true;
            Progress = 0;
            Status = resized ? $"Trimming and converting to {(_outputSize == OutputSize.P720 ? "720p" : "480p")} MP4..." : _mode == TrimMode.Lossless ? "Trimming (lossless copy)..." : "Trimming (frame-accurate re-encode, this can take a while)...";

            var progress = new Progress<double>(p => { if (IsBusy) Progress = p * 100; });
            try
            {
                await _trimmer.TrimAsync(_inputPath, output, _startTime, _endTime, _mode, _outputSize, _videoCodec, progress, _cts.Token);
                Progress = 100;
                Status = $"Saved {output}";
            }
            catch (OperationCanceledException)
            {
                Progress = 0;
                Status = "Trim canceled.";
            }
            catch (Exception ex)
            {
                Progress = 0;
                Status = "Trim failed.";
                _dialogs.ShowError(ex.Message);
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                IsBusy = false;
            }
        }

        private void SetMode(TrimMode mode)
        {
            _mode = mode;
            OnPropertyChanged(nameof(IsLossless));
            OnPropertyChanged(nameof(IsFrameAccurate));
        }

        public static string Format(TimeSpan t) => t.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

        // Accepts "ss", "mm:ss" or "hh:mm:ss", each with optional ".fff".
        private static bool TryParseTime(string? text, out TimeSpan result)
        {
            result = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string[] parts = text.Trim().Split(':');
            if (parts.Length > 3) return false;

            double total = 0;
            foreach (string part in parts)
            {
                if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < 0) return false;
                total = total * 60 + value;
            }

            result = TimeSpan.FromSeconds(total);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
