using Tinyverse.UI;
using UnityEngine;

namespace Tinyverse.Bootstrap
{
    public sealed partial class WorldSession
    {
        IFilePicker filePicker;
        bool pickerOpen;
        // The cache copy of the chosen file; Upload sends it and it is deleted afterwards, success or not.
        string chosenCopy;

        /// <summary>Whether the system file picker is open (it pauses the app; see <see cref="AppLifecycle"/>).</summary>
        public bool FilePickerOpen => pickerOpen;

        /// <summary>
        /// On Android the upload field is Choose... (SPEC_ANDROID 8): the system picker copies the document to the
        /// cache, Upload sends that copy through the usual upload path, and the copy is deleted. Elsewhere the panel
        /// keeps its path field and nothing here runs.
        /// </summary>
        void WireFilePicker(BuildPanel panel)
        {
            bool android = ClientPlatform.Current == RuntimePlatform.Android;
            panel.SetFilePickerMode(android);
            if (!android) return;
            filePicker = options.FilePicker ?? new AndroidFilePicker();
            UIOn<System.Action>(h => panel.ChooseFileRequested += h, h => panel.ChooseFileRequested -= h, () => ChooseFile(panel));
        }

        void ChooseFile(BuildPanel panel)
        {
            if (pickerOpen || filePicker == null) return;
            pickerOpen = true;
            filePicker.Pick(result =>
            {
                pickerOpen = false;
                if (disposed)
                {
                    if (result.Status == PickStatus.Picked) PickedFile.Delete(result.File.Path);
                    return;
                }
                switch (result.Status)
                {
                    case PickStatus.Picked:
                        // A second choice replaces the first, whose copy is no longer needed.
                        DropChosenCopy();
                        chosenCopy = result.File.Path;
                        panel.SetChosenFile(result.File.Path, result.File.DisplayName);
                        panel.SetUploadStatus("");
                        break;
                    case PickStatus.Failed:
                        panel.SetUploadStatus(string.IsNullOrEmpty(result.Error) ? "The file cannot be read." : result.Error, error: true);
                        break;
                    // Cancelled: nothing changes.
                }
            });
        }

        async void UploadFromPanel(string path, string name, BuildPanel panel)
        {
            bool ours = chosenCopy != null && path == chosenCopy;
            try
            {
                await UploadImageAsync(path, name, panel);
            }
            finally
            {
                if (ours)
                {
                    if (!disposed) panel.SetChosenFile(null, null);
                    DropChosenCopy();
                }
            }
        }

        void DropChosenCopy()
        {
            if (chosenCopy == null) return;
            PickedFile.Delete(chosenCopy);
            chosenCopy = null;
        }

        void PickerDispose() => DropChosenCopy();
    }
}
