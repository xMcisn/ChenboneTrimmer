using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VideoTrimmer.ViewModels;

namespace VideoTrimmer
{
    // Playback is purely a view concern (MediaElement), so it lives here. Trim logic lives in MainViewModel.
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm;
        private readonly DispatcherTimer _timer;
        private bool _isPlaying, _previewAvailable;
        private bool _resumeAfterScrub;

        public MainWindow(MainViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;

            _vm.PropertyChanged += Vm_PropertyChanged;
            _vm.SeekRequested += Seek;

            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
            _timer.Tick += Timer_Tick;
            _timer.Start();
        }

        private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.MediaSource)) LoadMedia(_vm.MediaSource);
        }

        private void LoadMedia(Uri? source)
        {
            Player.Stop();
            SetPlaying(false);
            _previewAvailable = false;
            Timeline.Value = 0;
            Player.Source = source;
            if (source == null) return;

            // Play + Pause forces the file to open and the first frame to render (ScrubbingEnabled). Muted, so no blip.
            Player.Play();
            Player.Pause();
        }

        private void Player_MediaOpened(object sender, RoutedEventArgs e)
        {
            _previewAvailable = true;
            Seek(TimeSpan.Zero);
        }

        private void Player_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
        {
            _previewAvailable = false;
            Player.Source = null;
            SetPlaying(false);
            _vm.Status = "Preview isn't available for this format on this PC, but trimming still works. Use the timeline or type Start/End times.";
        }

        private void Player_MediaEnded(object sender, RoutedEventArgs e)
        {
            Player.Pause();
            SetPlaying(false);
            Seek(_vm.EndTime);
        }

        // Follows the player only while playing, and pauses exactly on the End marker.
        private void Timer_Tick(object? sender, EventArgs e)
        {
            if (!_previewAvailable || !_isPlaying || Timeline.IsDragging) return;

            TimeSpan pos = Player.Position;
            if (pos >= _vm.EndTime)
            {
                Player.Pause();
                SetPlaying(false);
                Seek(_vm.EndTime);
                return;
            }

            _vm.CurrentPosition = pos;
            Timeline.Value = pos.TotalSeconds;
        }

        // Fired while scrubbing the track or dragging a trim handle (already clamped by the control).
        private void Timeline_ScrubRequested(object? sender, double seconds)
        {
            TimeSpan pos = TimeSpan.FromSeconds(seconds);
            if (_previewAvailable) Player.Position = pos;
            _vm.CurrentPosition = pos;
        }
        // Pause (and mute) for the whole drag so only one seek happens before playback resumes.
        private void Timeline_ScrubStarted(object? sender, EventArgs e)
        {
            _resumeAfterScrub = _isPlaying;
            if (!_isPlaying) return;

            Player.Pause();
            SetPlaying(false);
        }

        private void Timeline_ScrubCompleted(object? sender, EventArgs e)
        {
            if (!_resumeAfterScrub || !_previewAvailable) return;
            _resumeAfterScrub = false;

            // Released on the End marker: stay paused there.
            if (_vm.CurrentPosition.TotalSeconds >= _vm.EndTime.TotalSeconds - _vm.FrameDuration / 2) return;

            Player.Play();
            SetPlaying(true);
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_previewAvailable) return;
            if (_isPlaying) { Pause(); return; }

            // At (or within half a frame of) the End marker: start over from the Start marker.
            if (_vm.CurrentPosition.TotalSeconds >= _vm.EndTime.TotalSeconds - _vm.FrameDuration / 2) Seek(_vm.StartTime);
            Player.Play();
            SetPlaying(true);
        }

        private void PreviewClip_Click(object sender, RoutedEventArgs e)
        {
            if (!_previewAvailable || _vm.EndTime <= _vm.StartTime) return;
            Seek(_vm.StartTime);
            Player.Play();
            SetPlaying(true);
        }

        private void PrevFrame_Click(object sender, RoutedEventArgs e) => Step(-_vm.FrameDuration);
        private void NextFrame_Click(object sender, RoutedEventArgs e) => Step(_vm.FrameDuration);
        private void GoToStart_Click(object sender, RoutedEventArgs e) => Seek(_vm.StartTime);
        private void GoToEnd_Click(object sender, RoutedEventArgs e) => Seek(_vm.EndTime);

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_vm.HasVideo || Keyboard.FocusedElement is TextBox) return;

            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.Left) { Step(shift ? -1.0 : -_vm.FrameDuration); e.Handled = true; }
            else if (e.Key == Key.Right) { Step(shift ? 1.0 : _vm.FrameDuration); e.Handled = true; }
        }

        private void Step(double seconds)
        {
            if (_isPlaying) Pause();
            double fd = _vm.FrameDuration;
            double target = _vm.CurrentPosition.TotalSeconds + seconds;
            if (fd > 0) target = Math.Round(target / fd) * fd; // land exactly on a frame
            Seek(TimeSpan.FromSeconds(Math.Max(0, target)));
        }

        // Every seek is kept inside the Start/End markers.
        private void Seek(TimeSpan pos)
        {
            if (pos < _vm.StartTime) pos = _vm.StartTime;
            if (pos > _vm.EndTime) pos = _vm.EndTime;

            if (_previewAvailable) Player.Position = pos;
            _vm.CurrentPosition = pos;
            Timeline.Value = pos.TotalSeconds;
        }

        private void Pause()
        {
            Player.Pause();
            SetPlaying(false);
            Seek(Player.Position); // re-sync the playhead to the frame actually shown
        }

        private void SetPlaying(bool playing)
        {
            _isPlaying = playing;
            Player.IsMuted = !playing; // silent while paused/scrubbing, audio only during playback
            PlayButton.Content = playing ? "Pause" : "Play";
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (_vm.IsBusy && _vm.CancelCommand.CanExecute(null)) _vm.CancelCommand.Execute(null);
            _timer.Stop();
            Player.Close();
        }
    }
}