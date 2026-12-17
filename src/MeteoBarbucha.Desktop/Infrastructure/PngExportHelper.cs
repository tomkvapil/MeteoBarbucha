using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Desktop.Infrastructure
{
    public static class PngExportHelper
    {
        /// <summary>
        /// Renders the specified Avalonia visual control to a crisp PNG file chosen via the native save dialog.
        /// Returns the saved file path on success, or null if cancelled / not renderable.
        /// </summary>
        public static async Task<string> ExportControlToPngAsync(
            Control target,
            Window ownerWindow,
            string filePrefix,
            string preferredDir = null)
        {
            if (target == null)
                return null;

            TopLevel topLevel = ownerWindow ?? TopLevel.GetTopLevel(target);
            if (topLevel?.StorageProvider == null)
                return null;

            double logicalWidth = target.Bounds.Width;
            double logicalHeight = target.Bounds.Height;
            if (logicalWidth < 4 || logicalHeight < 4)
                return null;

            double scale = Math.Max(1.0, Math.Min(2.0, topLevel.RenderScaling > 0 ? topLevel.RenderScaling : 1.0));
            int pxWidth = Math.Clamp((int)Math.Round(logicalWidth * scale), 16, 4096);
            int pxHeight = Math.Clamp((int)Math.Round(logicalHeight * scale), 16, 4096);
            double dpi = 96.0 * (pxWidth / logicalWidth);

            string safePrefix = SanitizeFileToken(string.IsNullOrWhiteSpace(filePrefix) ? "export" : filePrefix);
            string suggestedName = $"MeteoBarbucha_{safePrefix}_{DateTime.Now:yyyyMMdd_HHmm}.png";

            IStorageFolder suggestedFolder = null;
            if (!string.IsNullOrWhiteSpace(preferredDir) && Directory.Exists(preferredDir))
            {
                try { suggestedFolder = await topLevel.StorageProvider.TryGetFolderFromPathAsync(preferredDir); }
                catch { /* ignore invalid folder path */ }
            }

            IStorageFile file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Uložit mapu / graf jako PNG",
                SuggestedFileName = suggestedName,
                SuggestedStartLocation = suggestedFolder,
                DefaultExtension = "png",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("Obrázek PNG") { Patterns = new[] { "*.png" } }
                }
            });

            if (file == null)
                return null;

            using var rtb = new RenderTargetBitmap(new PixelSize(pxWidth, pxHeight), new Vector(dpi, dpi));
            rtb.Render(target);

            await using Stream stream = await file.OpenWriteAsync();
            rtb.Save(stream);

            string savedPath = file.Path?.LocalPath ?? file.Name;
            AppLogger.Info($"[Export] Uložen PNG snímek ({pxWidth}×{pxHeight} px): {savedPath}");
            return savedPath;
        }

        private static string SanitizeFileToken(string token)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = token.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (char.IsWhiteSpace(c) || Array.IndexOf(invalid, c) >= 0 || c == '/' || c == '\\')
                    chars[i] = '_';
            }
            return new string(chars);
        }
    }
}
