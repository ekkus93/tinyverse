package net.tinyverse.picker;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Files;

/**
 * Checks PickedCopy on a desktop JDK: every failure leaves the picked-files cache empty, and a following pick still
 * works. Not part of the APK: Unity and Gradle ignore this folder. To run it, from the .androidlib folder, with the
 * JDK that comes with Unity's Android module:
 *
 *   J=~/Unity/Hub/Editor/6000.6.11f1/Editor/Data/PlaybackEngines/AndroidPlayer/OpenJDK/bin
 *   $J/javac -d "$TMPDIR/picker-check" src/main/java/net/tinyverse/picker/PickedCopy.java \
 *       test~/net/tinyverse/picker/PickedCopyCheck.java
 *   $J/java -cp "$TMPDIR/picker-check" net.tinyverse.picker.PickedCopyCheck
 */
public final class PickedCopyCheck {
    private static int failures;

    public static void main(String[] args) throws Exception {
        File cache = Files.createTempDirectory("tv-picked-check").toFile();
        try {
            openThatThrows(cache);
            openThatReturnsNull(cache);
            readThatFailsPartWay(cache);
            closeThatFailsAfterACompleteCopy(cache);
            aCopyIsCappedAtTheLimit(cache);
            aGoodPickAfterTheFailures(cache);
        } finally {
            deleteTree(cache);
        }
        if (failures > 0) {
            System.out.println(failures + " check(s) failed");
            System.exit(1);
        }
        System.out.println("picker copy: all checks passed");
    }

    static void openThatThrows(File cache) {
        expectFailure("an open that throws", cache, new PickedCopy.Source() {
            public InputStream open() throws Exception {
                throw new SecurityException("the provider refused");
            }
        });
    }

    static void openThatReturnsNull(File cache) {
        expectFailure("an open that returns null", cache, new PickedCopy.Source() {
            public InputStream open() {
                return null;
            }
        });
    }

    static void readThatFailsPartWay(File cache) {
        expectFailure("a read that fails part way", cache, new PickedCopy.Source() {
            public InputStream open() {
                return new InputStream() {
                    int given;
                    public int read() throws IOException {
                        if (given++ >= 40000) throw new IOException("the connection dropped");
                        return 7;
                    }
                };
            }
        });
    }

    static void closeThatFailsAfterACompleteCopy(File cache) throws Exception {
        File f = PickedCopy.copy(cache, "a.png", new PickedCopy.Source() {
            public InputStream open() {
                return new ByteArrayInputStream(new byte[] {1, 2, 3}) {
                    @Override
                    public void close() throws IOException {
                        throw new IOException("close failed");
                    }
                };
            }
        }, 100);
        check("a complete copy survives a failing close of the document", f.isFile() && f.length() == 3);
        f.delete();
        f.getParentFile().delete();
        check("and cleans up normally afterwards", empty(cache));
    }

    static void aCopyIsCappedAtTheLimit(File cache) throws Exception {
        File f = PickedCopy.copy(cache, "big.glb", source(new byte[5000]), 1025);
        check("a copy stops at the limit, so an oversize file is still seen as oversize", f.length() == 1025);
        f.delete();
        f.getParentFile().delete();
    }

    static void aGoodPickAfterTheFailures(File cache) throws Exception {
        File f = PickedCopy.copy(cache, "owl.glb", source(new byte[] {'g', 'l', 'T', 'F'}), 100);
        check("a pick after the failures succeeds", f.isFile() && f.getName().equals("owl.glb") && f.length() == 4);
        check("in a folder of its own", f.getParentFile().getParentFile().equals(cache));
    }

    static PickedCopy.Source source(final byte[] bytes) {
        return new PickedCopy.Source() {
            public InputStream open() {
                return new ByteArrayInputStream(bytes);
            }
        };
    }

    static void expectFailure(String what, File cache, PickedCopy.Source source) {
        boolean threw = false;
        try {
            PickedCopy.copy(cache, "x.png", source, 1024 * 1024 + 1);
        } catch (Exception e) {
            threw = true;
        }
        check(what + " is reported", threw);
        check(what + " leaves no file or folder", empty(cache));
    }

    static boolean empty(File dir) {
        String[] left = dir.list();
        return left != null && left.length == 0;
    }

    static void check(String what, boolean ok) {
        System.out.println((ok ? "ok   " : "FAIL ") + what);
        if (!ok) failures++;
    }

    static void deleteTree(File f) {
        File[] children = f.listFiles();
        if (children != null) for (File c : children) deleteTree(c);
        f.delete();
    }
}
