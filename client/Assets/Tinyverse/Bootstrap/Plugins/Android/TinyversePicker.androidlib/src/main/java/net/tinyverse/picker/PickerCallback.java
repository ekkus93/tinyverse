package net.tinyverse.picker;

/** Implemented from C# with an AndroidJavaProxy. Called on a Java thread, not on Unity's main thread. */
public interface PickerCallback {
    /** The chosen document was copied to {@code path}, a file in the app's cache that the caller deletes. */
    void onPicked(String path, String displayName);

    /** The person closed the picker without choosing. */
    void onCancelled();

    /** The picker could not be shown, or the document could not be read. */
    void onError(String message);
}
