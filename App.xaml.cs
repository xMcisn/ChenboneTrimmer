using System.Windows;
using VideoTrimmer.Services;
using VideoTrimmer.ViewModels;

namespace VideoTrimmer
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            string? ffmpegPath = FfmpegTrimmer.Locate();
            if (ffmpegPath == null)
            {
                MessageBox.Show("ffmpeg.exe was not found.\n\nPlace ffmpeg.exe next to VideoTrimmer.exe or add its folder to PATH.", "Video Trimmer", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            var viewModel = new MainViewModel(new FfmpegTrimmer(ffmpegPath), new DialogService());
            new MainWindow(viewModel).Show();
        }
    }
}
