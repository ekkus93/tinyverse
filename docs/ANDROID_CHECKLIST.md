# Android device checklist

The walkthrough for release item AI in [TODO_ANDROID.md](TODO_ANDROID.md):
every in-scope item of [SPEC_ANDROID.md](SPEC_ANDROID.md) section 1, done by
the host on the Galaxy A54 with the recorded release APK. It also takes in
the device checks still open from the review
([TODO_ANDROID_REVIEW.md](TODO_ANDROID_REVIEW.md)), marked *(open check)*.

Each step says what to do and what should happen. Tick it when it does; write
what happened instead when it does not. The whole walk takes about 45
minutes.

## Before you start

Done at the PC, not by the host:

- [ ] Install the release APK on the phone (`adb install -r`) and note its
  SHA-256 and the phone's Android version.
- [ ] Start a fresh `town` world with a password, over TLS:
  `tinyverse-server init --template town <dir>`, then
  `TINYVERSE_PASSWORD=… tinyverse-server password <dir> --set-from-env`, then
  `tinyverse-server run <dir> --bind <LAN address> --self-signed`. Keep the
  `join with wss://…#sha256=…` line it prints.
- [ ] Add the touch fixture to the fresh `town`, before the phone joins. The
  template's only scripted object is the timer-driven clock sign, so nothing
  in it reacts to a tap. With the world running, and its URL and the owner
  token (`<dir>/owner.token`) given to `tv-cli` (add `--ca-file <dir>/cert.pem`
  for a self-signed `wss://`):
  ```
  TV="tv-cli --url <world URL> --token-file <dir>/owner.token"
  $TV create --shape cylinder --pos=-1.5,0.1,-8.5 --scale 0.8,0.2,0.8 \
      --color '#d94f30' --object-name touch-test --text "Touch me"
  $TV script set <id> scripts/lua/counter.lua
  ```
  `create` prints the new object with its `<id>`. The spawn point is
  (0, 0, -11) facing +Z, so `touch-test` is a red disc about 3 m ahead and a
  little left of where the phone arrives, inside the 10 m touch radius.
  Confirm it is running and touchable:
  `$TV script get <id> >/dev/null` says `running`; `$TV touch <id>` says
  `touched object <id>`; `$TV look --radius 6` lists `touch-test` as
  `scripted touchable` with its text counting up ("Pressed once"). Its count
  is stored, so recreate the world, or `$TV script set <id> …` on a new
  object, to start again from zero. Note the id for section 3.
- [ ] Start a second `town`, no password, with `--no-tls` on another port,
  for the plain `ws://` step.
- [ ] Start the Linux player on the PC and join the same world as `Linux`.
- [ ] Start `adb logcat` for the app, to check at the end.
- [ ] The phone is on the same Wi-Fi as the PC, battery saver off.

## 1. Connecting

- [ ] Open the app. The Connect screen shows Address, Display name and
  Password; there is no "Host a world".
- [ ] Tap Connect with the address empty. An error asks for an address, and
  the RECENT WORLDS heading and its hint stay clear of each other.
- [ ] Enter the `wss://` address with the last character of the fingerprint
  changed. Connecting is refused because the certificate does not match.
- [ ] Enter the right address and a wrong password. Refused: "Wrong password
  for this world."
- [ ] Enter the right password and the name `Phone`. You join the town, and
  one tap on Connect was enough.
- [ ] Leave from the menu, then join again from RECENT WORLDS (double-tap).
  It joins without asking for the password again (the token is remembered).
- [ ] Join the second world by its plain `ws://` address. It joins; leave
  it again and go back to the first world.

## 2. Moving and looking

- [ ] Put a thumb on the left of the screen and push. The joystick appears
  under it and the avatar walks; push to the edge and it runs.
- [ ] Drag one finger on the right. The camera turns. Walk and turn at the
  same time with two thumbs.
- [ ] Pinch on the world. The camera zooms in and out. A pinch with one
  finger on the joystick side also zooms, and does not walk.
- [ ] Tap Fly. Hold Up: the avatar rises. Push the joystick: it flies level.
  Hold Down: it lands and the status goes back to Walk. (Up stays where it
  is; Down appears under it, right of Fly. Nothing covers the view cube.)
- [ ] Tap Up while walking. The avatar jumps.
- [ ] Use the view cube and its + and − buttons. The view turns and zooms.
- [ ] *(open check)* Rest the left thumb on the chat log and move it. Note
  whether the avatar walks.

## 3. Sitting and touching

- [ ] Tap a bench. The avatar sits; the stand-up button appears. Tap it to
  stand.
- [ ] Tap `touch-test`, the red disc a few metres ahead of the spawn point
  (setup above). Its floating count goes up by exactly one, and one chat line
  "Phone pressed the button. That makes N." shows on the phone and on Linux.
- [ ] Click the same disc on Linux. Again exactly one more on the floating
  count and one chat line, on both clients, the same as the phone's tap.
- [ ] Lock the phone for a few seconds, then unlock it. The app reconnects
  by itself and you are where you were.

## 4. Chat and people

- [ ] Tap the chat button and type a message. The keyboard opens, the chat
  box stays above it, and the message shows on the phone and on Linux.
- [ ] Linux sends a message. It shows on the phone under Linux's name.
- [ ] Open the people list. It shows `Phone (you)` and `Linux`.

## 5. Owner admin

At the PC, make Phone an owner (`tinyverse-server user set-role <dir>
<Phone's id> owner`, from `user list`), then rejoin on the phone. Start two
visitors with `tv-cli connect --name Alice --stay` and `--name Bob --stay`.

- [ ] The people list shows `Phone (you) · owner` and a ⋮ button beside
  Alice and Bob.
- [ ] Tap ⋮ beside Alice. Her menu opens fully on the screen, inside the
  people sheet.
- [ ] Set Alice to Visitor. "Alice is now visitor."
- [ ] Kick Alice. It asks to confirm, then "Alice was kicked."
- [ ] Ban Bob. It asks to confirm, then "Bob was banned."

## 6. Inventory, wearing, appearance

- [ ] Build a cone (section 7 shows how), select it and tap Take into
  inventory. It leaves the world and shows in Items.
- [ ] In Items, Wear it on the Head. The Wear dialog's Cancel button sits
  inside the dialog. The cone appears on the head.
- [ ] Adjust: tap a size field. The field shows above the keyboard while
  you type. Set size 0.5, close the keyboard, Save. The cone is a small hat.
- [ ] Take it off and wear it again. The small fit comes back.
- [ ] Linux sees the hat on Phone's head.
- [ ] Open Menu → Appearance. Cancel and Done are whole at the bottom.
- [ ] Tap a colour field and type a colour. The field shows above the
  keyboard while you type; close the keyboard and the colour changes.
- [ ] Tap Done. The camera goes back to the view it had before. Linux sees
  the new look.

## 7. Building

While the build panel is open, the left 40% of the world view is still the
joystick: a tap there walks, it does not select or place. Tap objects and
ground to the right of it.

- [ ] Open Build. Pick Box and Place, then tap the ground. A box appears
  there.
- [ ] With Place still on, put a finger on the ground, slide it and lift. The
  preview follows the finger and the box is placed where it lifts. (Shapes
  are not dragged out of the shape row.)
- [ ] Start a drag and put a second finger down. The drag is cancelled and
  nothing is placed.
- [ ] Select the box (Select tool, tap it). Drag the move, rotate and scale
  handles. Each changes the box, and the camera stays still while dragging.
- [ ] Start a handle drag and put a second finger down. The box goes back.
- [ ] Undo and Redo. The last change goes and comes back.
- [ ] Duplicate the box, then Delete the copy.
- [ ] Change the name in the Object tab and the colour in the Build tab's
  Colour picker. Linux sees both.
- [ ] *(open check)* Start a scroll in the Object tab with the finger on a
  text field. Note whether the keyboard opens.
- [ ] Turn on Multi, tap two boxes, Link. Move one: both move. Unlink, then
  move one: only that one moves.
- [ ] Script tab: the keyboard stays down until you tap the code. Tap the
  code, type a line; the line you type shows above the keyboard. Close the
  keyboard: the page scrolls back.
- [ ] Tap empty ground. The selection clears.
- [ ] Linux sees every box Phone built, and Phone sees a sphere Linux builds.

## 8. Uploading

- [ ] Select a box, tap Choose… and pick a PNG in Android's picker. The app
  reconnects (normal after a file pick) with the box still selected, and the
  file name shows beside Choose….
- [ ] Upload it, type its name in Picture. The box shows the picture, on the
  phone and on Linux.
- [ ] Choose a GLB and upload it, then type its name in Mesh. The box takes
  the mesh's shape. Empty Mesh: it is a box again.
- [ ] Choose a file over the limit (a PNG over 512 KB) and Upload. The
  panel refuses it, naming the limit ("The picture is larger than the 512
  KiB limit.").
- [ ] Linux uploads a picture onto its sphere. Phone sees it.

## 9. Settings and the back button

- [ ] Open Menu → Settings. Change the UI scale: the UI resizes, and buttons
  stay big enough to tap. Put it back.
- [ ] The back button closes the open panel; with nothing open it opens the
  menu.
- [ ] The screen does not sleep while in the world.

## At the end

At the PC:

- [ ] `adb logcat` for the app holds no errors or exceptions beyond the
  expected refusals (fingerprint, password, oversize file) and Unity's
  asset-pack probe.
- [ ] Record the date, APK SHA-256, Android version and any failures in
  TODO_ANDROID.md under AI, then stop the server and delete the test world.
