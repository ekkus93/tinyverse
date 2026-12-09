package net.tinyverse.picker;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import java.io.File;

/** Entry point called from C# (Bootstrap/AndroidFilePicker.cs). */
public final class TinyversePicker {
    /** Largest copy made: a little over the biggest upload (1 MiB), so an oversize file is still seen as oversize. */
    static final long MAX_COPY_BYTES = 1024 * 1024 + 1;

    private static PickerCallback pending;

    private TinyversePicker() {}

    /** Shows the system file picker for PNG, JPEG and GLB. One pick at a time; a second one is refused. */
    public static void pick(Activity host, PickerCallback callback) {
        synchronized (TinyversePicker.class) {
            if (pending != null) {
                callback.onError("The file picker is already open.");
                return;
            }
            pending = callback;
        }
        try {
            host.startActivity(new Intent(host, PickerActivity.class));
        } catch (RuntimeException e) {
            take();
            callback.onError("The file picker could not be opened: " + e.getMessage());
        }
    }

    /** Takes the waiting callback (null if none), so each pick is answered once. */
    static synchronized PickerCallback take() {
        PickerCallback c = pending;
        pending = null;
        return c;
    }

    static File pickedDir(Context context) {
        return new File(context.getCacheDir(), "tv-picked");
    }

    /** Deletes copies left behind by an earlier run (the app was killed before the upload finished). */
    public static void cleanStale(Context context) {
        deleteTree(pickedDir(context));
    }

    private static void deleteTree(File f) {
        File[] children = f.listFiles();
        if (children != null) for (File c : children) deleteTree(c);
        f.delete();
    }
}
