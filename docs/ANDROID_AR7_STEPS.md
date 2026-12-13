# AR7: finger building and thumb checks

The steps for the physical part of AR7 in
[TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md): the host
with the Galaxy A54 in hand, about 15 minutes. The agent prepares the world
and the phone, watches the log, and records what happens; the host only
touches the phone. Use a real finger and thumb throughout: adb's injected
touches do not count here.

The rules being checked are in
[SPEC_ANDROID.md](SPEC_ANDROID.md#5-build-mode-by-finger) sections 4.2 and 5.
Each step says what to do and what should happen. Say what happened instead
when it does not; the agent notes it.

## Before you start (the agent)

- [ ] A fresh `town` world over `ws://` on the LAN:
  `tinyverse-server init --template town <dir>`, then
  `tinyverse-server run <dir> --bind <LAN address> --no-tls`.
- [ ] The phone has the APK under test, Wi-Fi on, battery saver off, and is
  joined to the world as `Phone`, standing at the spawn point.
- [ ] A watcher joins as `Watcher` (`tv-cli connect`) and, once the phone is
  in, says 40 numbered lines ("line 1" … "line 40"), so the phone's chat log
  is full enough to scroll.
- [ ] `adb logcat -s Unity` runs for the app, to check at the end that no
  exception was logged.
- [ ] The Linux player is ready on the PC for the last section.

## 1. Moving with chat on screen

Hold the phone in landscape, both thumbs as in ordinary use.

- [ ] Open chat. With the left thumb, drag up and down starting **on the
  chat log**. Note which happens: the log scrolls, or the avatar walks.
- [ ] Start the same drag **just beside the log**, in the movement area
  (left 40% of the screen) but not on the log. Note which happens.
- [ ] Walk around the square for half a minute with chat open, as you
  normally would. Note whether the log ever gets in the way of walking.
- [ ] Scroll the log back to "line 1" and down to "line 40". The log should
  scroll smoothly without the avatar moving.
- [ ] Tap the **−** button at the log's top right: the log shrinks to its
  newest lines and the area beside it is free for walking. Tap **+** to
  bring it back.
- [ ] Tap the chat box, type "hi" and send it. The watcher should see it.

## 2. Placing and looking

Open Build.

- [ ] Pick Box and Place. **Tap** the ground: a box appears where you
  tapped.
- [ ] Still with Place, put a finger on the ground and **slide** it, then
  lift: the preview follows the finger and the box is placed where it
  lifts. (There is no drag from the shape row: the shape row only picks the
  shape.)
- [ ] Start that slide again and put a second finger down: the placement is
  cancelled. Lift both fingers: nothing is placed.
- [ ] Pick Select and drag across empty ground: the view turns and nothing
  is placed or selected.

## 3. Handles

- [ ] Select a box (Select tool, tap it). Hold the left thumb on the
  joystick area while you drag the **move** handle with the right finger.
  The avatar and the camera stay still during the handle drag; the box
  moves.
- [ ] Do the same with the **rotate** and the **scale** handles.
- [ ] Start a move-handle drag, then put a second finger down: the box jumps
  back to where it was. Lift both fingers: it stays there.

## 4. The rest of the toolbar

- [ ] Undo, then Redo: the last change goes and comes back.
- [ ] Duplicate the box, then Delete the copy.
- [ ] Selecting switches the Build panel to its Object tab; that is by
  design. Go back to the Build tab for the next steps.
- [ ] Turn on Multi, tap two boxes: both are selected. Tap one again: only
  the other stays selected. Turn Multi off.
- [ ] Tap empty ground: the selection clears.

## 5. Scrolling the Object tab

- [ ] Select a box and open the Object tab. Put the finger **on the Name
  field** and scroll the page up and down. Note whether the page scrolls,
  and whether the keyboard opens.
- [ ] Do the same starting on the Text field.
- [ ] Now **tap** the Name field deliberately: the keyboard opens with the
  caret in the field. Close the keyboard.

## 6. Linux (the agent)

- [ ] In the Linux player, with the mouse: select an object, drag each
  handle (move, rotate, scale), place with the Place tool (the preview
  follows the pointer and a click places), Escape during a handle drag (the
  object goes back), Undo and Redo (buttons and Ctrl+Z, Ctrl+Y).

## Afterwards (the agent)

Record the APK, phone and Android version, each step's outcome and which
gesture claimed the starting touch in sections 1 and 5, in AR7 in
[TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md). A
confirmed problem gets a fix with a focused test, and that step is repeated
with a real thumb on the fixed build. Then stop the world and the watcher.
