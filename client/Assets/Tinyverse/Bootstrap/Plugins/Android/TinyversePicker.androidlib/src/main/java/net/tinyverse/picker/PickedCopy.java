package net.tinyverse.picker;

import java.io.Closeable;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.UUID;

/**
 * Copies one picked document into a folder of its own under the picked-files cache, all or nothing: whatever fails
 * (opening the document, reading, writing or closing the copy) deletes the copy and its folder and throws. Plain Java,
 * with no Android types, so test~/PickedCopyCheck.java can run it on a desktop JDK.
 */
final class PickedCopy {
    /** Opens the document; may throw (a provider can refuse) or return null. */
    interface Source {
        InputStream open() throws Exception;
    }

    private PickedCopy() {}

    static File copy(File pickedDir, String name, Source source, long maxBytes) throws Exception {
        File dir = new File(pickedDir, UUID.randomUUID().toString());
        if (!dir.mkdirs() && !dir.isDirectory()) throw new IOException("no cache folder");
        File file = new File(dir, name);
        InputStream in = null;
        OutputStream out = null;
        boolean done = false;
        try {
            in = source.open();
            if (in == null) throw new IOException("the document cannot be opened");
            out = new FileOutputStream(file);
            byte[] buffer = new byte[16 * 1024];
            long total = 0;
            int n;
            while (total < maxBytes && (n = in.read(buffer)) > 0) {
                int take = (int) Math.min(n, maxBytes - total);
                out.write(buffer, 0, take);
                total += take;
            }
            // A copy whose close fails may be incomplete: that is a failure like any other.
            out.close();
            out = null;
            done = true;
            return file;
        } finally {
            closeQuietly(out);
            // Once the copy is complete, a document that fails to close does not undo it.
            closeQuietly(in);
            if (!done) {
                file.delete();
                dir.delete();
            }
        }
    }

    private static void closeQuietly(Closeable c) {
        if (c == null) return;
        try {
            c.close();
        } catch (Exception ignored) {
            // nothing more to do
        }
    }
}
