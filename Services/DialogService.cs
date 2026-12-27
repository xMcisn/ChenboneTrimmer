using System.Windows;
using Microsoft.Win32;

namespace VideoTrimmer.Services
{
    public interface IDialogService
    {
        string? OpenVideo();
        string? SaveVideo(string suggestedPath, string extension);
        void ShowError(string message);
    }

    public sealed class DialogService : IDialogService
    {
        private const string VideoFilter = "Video files|*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.wmv;*.webm;*.mpg;*.mpeg;*.ts;*.mts;*.m2ts;*.flv;*.3gp|All files|*.*";

        public string? OpenVideo()
        {
            var dialog = new OpenFileDialog { Title = "Open Video", Filter = VideoFilter };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public string? SaveVideo(string suggestedPath, string extension)
        {
            // Same extension as the source = same container, so every stream can be copied as-is.
            string ext = extension.TrimStart('.');
            var dialog = new SaveFileDialog
            {
                Title = "Save Trimmed Clip",
                FileName = System.IO.Path.GetFileName(suggestedPath),
                InitialDirectory = System.IO.Path.GetDirectoryName(suggestedPath),
                DefaultExt = extension,
                AddExtension = true,
                Filter = $"{ext.ToUpperInvariant()} video|*.{ext}",
                OverwritePrompt = true
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        public void ShowError(string message) => MessageBox.Show(message, "Video Trimmer", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
