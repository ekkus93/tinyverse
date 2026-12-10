package net.tinyverse.picker;

import android.app.Activity;
import android.content.Intent;
import android.database.Cursor;
import android.net.Uri;
import android.os.Bundle;
import android.provider.OpenableColumns;
import java.io.File;
import java.io.InputStream;

/**
 * Launches ACTION_OPEN_DOCUMENT, copies the chosen document into the app's cache (under its own display name, so the
 * upload's default name comes from it) and reports to the waiting {@link PickerCallback}.
 */
public final class PickerActivity extends Activity {
    private static final int REQUEST = 4101;
    // GLB files often come as application/octet-stream; the upload's own checks reject what is not valid.
    private static final String[] MIME_TYPES = {
        "image/png", "image/jpeg", "model/gltf-binary", "application/octet-stream"
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        if (state != null) return; // recreated while the picker is up: the result still comes to onActivityResult
        Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        intent.addCategory(Intent.CATEGORY_OPENABLE);
        intent.setType("*/*");
        intent.putExtra(Intent.EXTRA_MIME_TYPES, MIME_TYPES);
        try {
            startActivityForResult(intent, REQUEST);
        } catch (RuntimeException e) {
            finishWith(null, null, "No file picker is available on this device.");
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != REQUEST) return;
        final Uri uri = (resultCode == RESULT_OK && data != null) ? data.getData() : null;
        if (uri == null) {
            finishWith(null, null, null);
            return;
        }
        new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    String name = displayName(uri);
                    File file = copy(uri, name);
                    finishWith(file.getAbsolutePath(), name, null);
                } catch (Exception e) {
                    finishWith(null, null, "The file cannot be read: " + e.getMessage());
                }
            }
        }, "tv-picker-copy").start();
    }

    private String displayName(Uri uri) {
        String name = null;
        Cursor c = null;
        try {
            c = getContentResolver().query(uri, new String[] {OpenableColumns.DISPLAY_NAME}, null, null, null);
            if (c != null && c.moveToFirst()) name = c.getString(0);
        } catch (RuntimeException e) {
            // fall back to the last path segment
        } finally {
            if (c != null) c.close();
        }
        if (name == null || name.isEmpty()) name = uri.getLastPathSegment();
        if (name == null) name = "file";
        // The name is only a file name: no folders, nothing that could leave the cache folder.
        name = name.replace('/', '_').replace('\\', '_');
        if (name.equals(".") || name.equals("..") || name.isEmpty()) name = "file";
        return name;
    }

    private File copy(final Uri uri, String name) throws Exception {
        return PickedCopy.copy(TinyversePicker.pickedDir(this), name, new PickedCopy.Source() {
            @Override
            public InputStream open() throws Exception {
                return getContentResolver().openInputStream(uri);
            }
        }, TinyversePicker.MAX_COPY_BYTES);
    }

    private void finishWith(String path, String name, String error) {
        PickerCallback callback = TinyversePicker.take();
        runOnUiThread(new Runnable() {
            @Override
            public void run() {
                finish();
            }
        });
        if (callback == null) {
            if (path != null) {
                File f = new File(path);
                f.delete();
                f.getParentFile().delete();
            }
            return;
        }
        if (error != null) callback.onError(error);
        else if (path == null) callback.onCancelled();
        else callback.onPicked(path, name);
    }
}
