using System.Collections.Generic;

namespace Tinyverse.UI
{
    /// <summary>A starter script the editor offers for an object without one.</summary>
    public readonly struct ScriptSnippet
    {
        public readonly string Title;
        public readonly string Source;

        public ScriptSnippet(string title, string source)
        {
            Title = title;
            Source = source;
        }
    }

    /// <summary>Starter scripts and the short API reference shown in the script section (the API of SPEC 14.3 and 14.4).</summary>
    public static class ScriptSnippets
    {
        public static IReadOnlyList<ScriptSnippet> All { get; } = new[]
        {
            new ScriptSnippet("React to a touch",
@"-- Touch the object to switch it between grey and gold.
local lit = false

function on_touch(who)
  lit = not lit
  self:set{ color = lit and ""#ffc83c"" or ""#808080"" }
  say(""Hello, "" .. who.name .. ""!"")
end
"),
            new ScriptSnippet("Speak every minute",
@"-- Says something once a minute.
function on_start()
  every(""chime"", 60)
end

function on_timer(name)
  if name == ""chime"" then
    say(""Another minute has gone by."")
  end
end
"),
            new ScriptSnippet("Count touches",
@"-- Counts touches and shows the total above the object.
-- The count is stored, so it survives a restart.
local count = store.get(""count"") or 0

local function show()
  self:set_text(""Touched "" .. count .. "" times"")
end

function on_start()
  show()
end

function on_touch(who)
  count = count + 1
  store.set(""count"", count)
  show()
end
"),
        };

        /// <summary>The help box's first line.</summary>
        public const string ReferenceIntro = "Scripts are Lua 5.4 and run on the server. Define the events you need; Save restarts the script.";

        /// <summary>The help box, in order. An entry without <see cref="ReferenceEntry.Code"/> is a heading or a note.</summary>
        public static IReadOnlyList<ReferenceEntry> ReferenceEntries { get; } = new[]
        {
            new ReferenceEntry(null, "EVENTS"),
            new ReferenceEntry("on_start()", "when saved, or when the world starts"),
            new ReferenceEntry("on_touch(who)", "someone clicked the object"),
            new ReferenceEntry("on_chat(who, text)", "someone spoke nearby"),
            new ReferenceEntry("on_timer(name)", "a timer fired"),
            new ReferenceEntry("on_message(from, text)", "another of your objects sent a message"),
            new ReferenceEntry("on_enter(who)  on_leave(who)", "someone came near or left (see watch)"),
            new ReferenceEntry("who", "a table: id, name, kind (\"human\" or \"agent\"), position"),
            new ReferenceEntry(null, "THE OBJECT"),
            new ReferenceEntry("self.position  self.rotation  self.scale", "{x, y, z}; rotation is yaw, pitch, roll in degrees"),
            new ReferenceEntry("self.color  self.material  self.solid  self.name", "colours are \"#rrggbb\""),
            new ReferenceEntry("self:set{ color = \"#ff0000\", ... }", "change any of them"),
            new ReferenceEntry("self:set_text(text)", "floating text, at most 100 characters"),
            new ReferenceEntry(null, "DOING THINGS"),
            new ReferenceEntry("say(text)", "speak in local chat"),
            new ReferenceEntry("timer(name, s)  every(name, s)  cancel(name)", "once, repeating, stop"),
            new ReferenceEntry("store.get(key)  store.set(key, value)", "small values kept across restarts"),
            new ReferenceEntry("send(target, text)", "message another of your objects, by name or id"),
            new ReferenceEntry("watch(radius)", "ask for on_enter and on_leave"),
            new ReferenceEntry("world.avatars(radius)  world.time()  world.name", "who is near, seconds since the start, the world's name"),
            new ReferenceEntry(null, "LIMITS"),
            new ReferenceEntry(null, "An event that works too long is stopped. Calls beyond a rate limit do nothing and return false. There is no io, os, require or load."),
        };

        /// <summary>The whole reference as plain text.</summary>
        public static string Reference
        {
            get
            {
                var sb = new System.Text.StringBuilder(ReferenceIntro);
                foreach (var e in ReferenceEntries)
                {
                    sb.Append('\n');
                    if (e.Code == null) sb.Append('\n').Append(e.Text);
                    else sb.Append(e.Code).Append("  ").Append(e.Text);
                }
                return sb.ToString();
            }
        }
    }

    /// <summary>One line of the script reference: code and what it does, or (without code) a heading or a note.</summary>
    public readonly struct ReferenceEntry
    {
        public readonly string Code;
        public readonly string Text;

        public ReferenceEntry(string code, string text)
        {
            Code = code;
            Text = text;
        }
    }
}
