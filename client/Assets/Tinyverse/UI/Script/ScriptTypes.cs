// Plain types of the script editor. They mirror, but do not reference, the protocol's ScriptInfo:
// the glue in Bootstrap translates between the two.
namespace Tinyverse.UI
{
    /// <summary>What the server says about an object's script.</summary>
    public enum ScriptState
    {
        /// <summary>The object has no script.</summary>
        None,
        Running,
        /// <summary>It stopped with an error (syntax error, runtime error or too many aborted events).</summary>
        Failed,
        /// <summary>Scripting is switched off in this world: the script can be read but not set.</summary>
        Disabled,
    }

    /// <summary>What the script section's status line shows.</summary>
    public enum ScriptEditorStatus
    {
        /// <summary>No object selected; the section is hidden.</summary>
        NothingSelected,
        /// <summary>Waiting for the object's script.</summary>
        Loading,
        /// <summary>The object has no script.</summary>
        NoScript,
        Running,
        Failed,
        /// <summary>Scripting is switched off in this world.</summary>
        Disabled,
        /// <summary>A save is on its way to the server.</summary>
        Saving,
        /// <summary>A remove is on its way to the server.</summary>
        Removing,
        /// <summary>The user may not read or write this object's script.</summary>
        NotAllowed,
    }
}
