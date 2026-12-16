# Commit ids changed by the December 15, 2026 history rewrites

On December 15, 2026 the history was rewritten, twice, to take personal
details (addresses, machine and network names, a home path) out of docs,
tests and two screenshots. Every commit keeps its message (apart from those
details), author, date and other files, but has a new id. Docs written
before the rewrite cite the old ids, for example "built from `185dcf7`";
this table gives the current id for each. Where a commit had two earlier
ids, both are listed: the original first, then the one it had for an hour
between the rewrites.

| Old id | Current id | Commit |
|---|---|---|
| `ca53773` | `2d0a4ba` | Initial commit |
| `2070cfe` | `dcf5ba3` | Add v1 spec and milestone TODO under docs/ |
| `d54feef` | `03a5bc6` | Add CLAUDE.md, run-wave skill and rustfmt hook |
| `fdf67ae` | `51b0a2d` | Add protocol schema, server workspace and world/store contracts |
| `47f944e` | `35c1c95` | Add Unity client project and client scripts |
| `9cc4b9e` | `b1d8441` | tv-store: SQLite persistence for objects, id counter and users (M2.B) |
| `4f934b0` | `2e8b7d5` | Merge branch 'worktree-agent-a045c0c67a54113bd' |
| `d838d5b` | `e7b5a82` | Implement tv-world rules: presence, movement, chat, objects, observe, moderation |
| `b8cfb84` | `95de414` | Add tv-world unit tests |
| `44196c9` | `b4c46b1` | Merge branch 'worktree-agent-a66d644e7c7e45b0e' |
| `f97d05f` | `cd97ba7` | Judge Walk/Run speed horizontally, with separate fall and rise limits |
| `3df0dd9` | `5cf41a8` | Add tv-mcp: MCP stdio bridge that joins a world as an agent avatar |
| `e034443` | `053c3b3` | Merge branch 'worktree-agent-a6efa816acb8fef4f' |
| `57d16d8` | `fe9365e` | Define protocol colours as sRGB |
| `9d48159` | `fc891f7` | tv-cli: test client, bots and end-to-end smoke tester (M1.C) |
| `5229bc9` | `6c9bc58` | Merge branch 'worktree-agent-ae6c21781e4ca3fad' |
| `ab5cdcd` | `386dfc3` | Avatar: local controller, orbit camera, remote interpolation, placeholder visual (M1.E) |
| `c444a54` | `f597b02` | Merge branch 'worktree-agent-a8799005703c787ea' |
| `c0baf04` | `ced39ed` | Net: TinyverseConnection, transports, token store and world addresses (M1.D) |
| `2c981ef` | `000bac0` | Merge branch 'worktree-agent-ad71d1045b6d2f116' |
| `a5df706` | `d7ac727` | World: prim meshes, instanced prim materials, ObjectRegistry and environment |
| `418fc2f` | `29f82ea` | Merge branch 'worktree-agent-ac00bd8fb860b3ece' |
| `d335bea` | `b802d5e` | Avatar: report the true move mode and real velocity |
| `481803e` | `19ef3c0` | Merge branch 'worktree-agent-a8799005703c787ea' |
| `638d199` | `05bb6ae` | World: treat PrimData.Color as sRGB, linearise for the shader in linear space |
| `2abf3ae` | `86c6777` | Merge branch 'worktree-agent-ac00bd8fb860b3ece' |
| `c87b3a4` | `4aa4585` | tv-server: networking, sessions, world task, persistence and host CLI |
| `b354666` | `29d9be8` | Merge master into tv-server branch |
| `3cdb1f6` | `a04d09f` | tv-server: pass against real tv-world/tv-store; admin pre-check; soak test |
| `0480784` | `ad62560` | Merge branch 'worktree-agent-ada9fe9e4fbf60b66' |
| `761902c` | `35207a8` | Host: start, supervise and stop the bundled server (M4.C, non-UI half) |
| `2be40e2` | `b1349ea` | Merge branch 'worktree-agent-a0103bc0239c621b8' |
| `bd1524d` | `56f30d1` | tv-cli: sRGB colours, Ack-checked admin, smoke against the real server |
| `50a6565` | `048ff8d` | Merge branch 'worktree-agent-ae6c21781e4ca3fad' |
| `978d7ff` | `b6d9eae` | tv-mcp: sRGB colours, real-server reply semantics, real-server test |
| `4306eec` | `6e264e9` | Merge branch 'worktree-agent-a6efa816acb8fef4f' |
| `53b5e38` | `a43ed59` | UI: connect, host, HUD, build, settings and moderation screens in UI Toolkit |
| `ae3eaa7` | `203a6bb` | Merge branch 'worktree-agent-a1b50157fd1e16fa8' |
| `cc10b35` | `9714385` | Update CLAUDE.md with the commands and Unity rules as built |
| `79b9f7b` | `3c37abc` | Bring walking and running MoveTo down to ground level |
| `bf63477` | `b2b361d` | Merge branch 'worktree-agent-a66d644e7c7e45b0e' |
| `0ff7e84` | `affea06` | tv-server: TLS, passwords off the command line, survive dead log pipes |
| `592b43f` | `c049f45` | Merge branch 'worktree-agent-ada9fe9e4fbf60b66' |
| `667f9c8` | `b8eb318` | Build: placement, selection, move/rotate/scale gizmos, duplicate, delete and undo (M2.D) |
| `78985bb` | `764e25a` | Merge branch 'worktree-agent-acdd38c11c01fa744' |
| `452d5fe` | `8231fb1` | Host: passwords via TINYVERSE_PASSWORD, wss:// support, tests against the real server |
| `9b3e8df` | `770d250` | Merge branch 'worktree-agent-a0103bc0239c621b8' |
| `e109865` | `25df847` | M3.D: agent API reference and example greeter agent |
| `eb8a023` | `87819ba` | Merge branch 'worktree-agent-ab20dcb71b69c069a' |
| `1906b5e` | `3a6a61f` | Fix token command examples to include the world directory |
| `f6a5966` | `cf19f2b` | M3.D follow-up: agent docs and greeter for ground-level MoveTo and wss:// |
| `eb3d2da` | `e742d4b` | Bootstrap: first glue files (WIP) |
| `e5a8660` | `f7ff5c5` | Merge master (Build module) |
| `0b211df` | `e934588` | Bootstrap: App state machine, WorldSession, hosting, settings, command line; bundle the se |
| `aa55877` | `8bb2fdd` | Bootstrap tests: EditMode glue tests, PlayMode tests against the real server and tv-cli |
| `8d03f8c` | `b01f3cf` | Build: convert the placement preview's sRGB colour for the shader, as the registry does |
| `81a96cd` | `6677ebd` | Avatar: lift the AI-agent badge clear of the name on name tags |
| `23f3d20` | `cce7229` | Packaging: scripts/package-linux.sh builds release server and player into dist/; leave-whi |
| `c36cdf8` | `c83fc05` | Bootstrap: recent worlds show the world's name; --demo-build keeps the panel's colour in s |
| `bc97d4e` | `264e171` | Merge branch 'worktree-agent-a2c0300676bef3da0' |
| `b15bafb` | `ac32ef3` | Record implementation status in TODO.md |
| `c787fa8` | `ca05fe7` | tv-server: unset appearance colours are all-zero; accurate tls modes |
| `4a3b4dc` | `5c64691` | Merge branch 'worktree-agent-ada9fe9e4fbf60b66' |
| `a288233` | `9b28030` | Document that an all-zero appearance colour means not set |
| `eb35967` | `b201573` | tv-cli: wss:// with --ca-file, readable TLS failures |
| `0dccdfd` | `7b2bfbe` | Merge branch 'worktree-agent-ae6c21781e4ca3fad' |
| `78fc451` | `0a580e8` | tv-mcp: wss:// with --ca-file; walking MoveTo ends on the ground |
| `3ac09f2` | `e39f059` | Merge branch 'worktree-agent-a6efa816acb8fef4f' |
| `0ecfbf9` | `9286b51` | Declare webpki-roots in the workspace dependency table |
| `793de32` | `49a509a` | Replace the per-report speed check with an accruing distance allowance |
| `2762a1c` | `22effc6` | Merge branch 'worktree-agent-a66d644e7c7e45b0e' |
| `9b3e143` | `4a18b10` | UI: fix elliptical pills, readable idle chat and hint, Join from Host while running, compa |
| `ed8e557` | `987b809` | Merge branch 'worktree-agent-a1b50157fd1e16fa8' |
| `72361ce` | `16a9e79` | Let a host rejoin their world from the Host screen while it runs |
| `272bea2` | `9555174` | World: selection outline instead of body tint; keyword-free fog and procedural ground grid |
| `01707dd` | `ac47b12` | Merge branch 'worktree-agent-ac00bd8fb860b3ece' |
| `d3106ba` | `c15feeb` | Avatar: cap name tag size on screen, hide own tag, friendlier placeholder |
| `64a4c0f` | `88d64e3` | Merge branch 'worktree-agent-a8799005703c787ea' |
| `91654ff` | `0b0a5cc` | Bootstrap: white is a real appearance colour; fog variants kept (Exp2) for URP shaders; de |
| `73f6ad2` | `f65546d` | Final integration pass: haze below the horizon, demo walk faces the spawn and drops from t |
| `e200713` | `e5f274a` | Update TODO status after the final integration pass |
| `83550ea` | `8f03663` | Host: order LAN addresses best-first |
| `8b7be66` | `0dc83f5` | Avatars: rigged human models (CC0 Quaternius) with idle, walk, jog, sprint, hover, fly and |
| `b3ad2be` | `897d466` | TLS pinning: tv-tls crate, self-signed certificates for every LAN address, tls fingerprint |
| `88ffde9` | `b7c48c9` | Unity client: wss:// over SslStream with certificate pins, trust prompt and remembered fin |
| `0f45471` | `6a36644` | TLS pinning: readable trust prompt, guest addresses best first, pinned Python agents, docs |
| `75bc0c8` | `57af110` | Merge branch 'worktree-agent-a57190a4f8ce48fcf' |
| `5f30e15` | `0bfc145` | Update TODO status: avatars, TLS for LAN guests and name tags done |
| `6b47c18` | `796b526` | SPEC: integrated graphics is the minimum; avatar content budget |
| `6c75931` | `1cc695c` | Avatars: lifelike MakeHuman people generated with MPFB (tools/avatars, reproducible): four |
| `897da46` | `242360d` | Merge branch 'worktree-agent-a649cce678cddcba1' |
| `9f9c8c2` | `fcc1589` | Use the repo's tmp/ for temporary files instead of the system /tmp |
| `69bb3a8` | `9914119` | Update TODO status: MakeHuman avatars are the default |
| `77b3b58` | `4ce3a92` | Avatars: calm standing idle of our own (upright, feet about hip-width apart, knees straigh |
| `f867af6` | `a2d0fe0` | Host test: do not depend on where the temp folder is |
| `e93f9c1` | `ad08412` | README: new screenshots, avatar line-up and a short clip; limitations brought up to date |
| `f9d4d14` | `904109b` | README: rename the two screenshots so cached copies of the old ones are not shown |
| `9def1d0` | `4ccb549` | World templates (work in progress): empty, room, house, town and island as TOML data in th |
| `8748ed9` | `c5cbde9` | Templates: softer grass, brighter water, larger ground for the house and town; fix the hos |
| `154ff86` | `8890c8c` | Templates: a less glaring town square; README pictures of each template |
| `1640d09` | `6ac727c` | Avatars: flying drawn above the position, and swimming in a sea of a ground |
| `f673b1b` | `eecafb7` | TODO: four issues from the play-test; internet play on hold, local network only for now |
| `7690f65` | `c7a2473` | Scripting design: Lua on the server, one script per object (SPEC 14), planned as milestone |
| `087b105` | `ec0aef3` | M5.0: scripting contracts (protocol, world types, store and script engine APIs) |
| `9231664` | `4ab60f0` | M5.B: world rules for scripting |
| `aa7c678` | `b02dc19` | Floating text may have line breaks |
| `fe59ddc` | `0d0c65f` | M5.C: script storage (schema V2: scripts, script_data, objects.text) |
| `5d61cfd` | `74e17a5` | Merge M5.C: script storage |
| `f4eb33c` | `c5d8409` | M5.D: floating text above objects, touching with a hover outline and a hand cursor |
| `ecc1f75` | `c94c516` | Merge M5.D: floating text and touch in the client |
| `0ff9015` | `880fd01` | Client: a sentence for the script error code; the connection test covers ScriptInfo |
| `94eaeb8` | `2337bc6` | M5.E: script editor in the build panel and a floating-text field |
| `a2ec0f7` | `dc5d2ed` | Merge M5.E: script editor and floating-text field in the build panel |
| `7a27d70` | `dc0712c` | M5.A, M5.F: the Lua script engine and the example scripts |
| `ae006e8` | `8e9a564` | Merge M5.A and M5.F: the Lua script engine and example scripts |
| `6202667` | `f413b8b` | M5.G: scripts run in the server |
| `68ca131` | `9fc8587` | M5.H (part 1): touch and scripts in tv-cli and tv-mcp |
| `d48fb94` | `34f1797` | M5.H: agent docs for touch and scripts, the Lua API reference, a door agent |
| `ad9a96f` | `857e7a7` | Tell the Lua language server about the script API's globals |
| `99eec8a` | `fc5c44d` | M5.I (client): touch, floating text, the script editor and object chat wired to the server |
| `c1e99bf` | `064a084` | Merge M5.I: scripting connected in the client |
| `cd1c283` | `3d6c7ca` | M5 done: scripting built and play-tested; notes from the play-test |
| `c50ac34` | `3b3811e` | Templates: teaparty, the Mad Tea-Party with 37 scripted objects |
| `11e5e1e` | `fc323ad` | M6.0: sitting design (SPEC 15) and its protocol contracts |
| `95e78c9` | `71fc70f` | M6.B (wip): sitting in the client |
| `5504b92` | `29e4bfa` | M6.A (server): sitting in tv-world, tv-store, tv-script and tv-server |
| `4c78475` | `87ab00b` | M6.A (tv-cli): sit and stand, --seat, /sit and /stand, seats in listings, the sit smoke ch |
| `1c79b17` | `deb6161` | M6.A (tv-mcp): sit_on and stand_up, seat on create and edit, seats and sitters in look, wh |
| `4435aed` | `857fef8` | M6.A: sitting in the agent docs; tick M6.A |
| `c02ef12` | `4067b68` | Merge branch 'master' into worktree-agent-ae2eabd2d11b3bddb |
| `49f3e14` | `e25e20b` | M6.B: sitting in the client |
| `cb1bd27` | `1ad42de` | M6 done: sitting merged, checked and running |
| `78d9770` | `45e9bd8` | M7.0: hover after a flying MoveTo; template name when hosting from the command line; plan  |
| `75166cb` | `2b270c3` | Plan M8: walking and running (SPEC 16) |
| `bd060f2` | `54fe584` | SPEC 16: Caps Lock acts as a held Shift |
| `91086a2` | `69dea72` | M7.B: touch, text and panels |
| `3abe78b` | `e155d50` | Merge branch 'worktree-agent-ae498ad37d7fe5465' |
| `d46eea1` | `d1edfb1` | M7.A: avatar poses: flying skims the ground, relaxed idle arms and hands, flat sitting han |
| `e74f02a` | `9973cc7` | Merge branch 'worktree-agent-aee7c6e800e28e63a' |
| `983fd42` | `aac5344` | M7.C: polish merged and checked; build panel layout; fix a race in the fake server of the  |
| `9f07681` | `ba13192` | Plan M9: the scripter agent (SPEC 17); M8 approved |
| `bc3198e` | `f722975` | M9.A: the scripter agent; shared agent code moved to agents/tvagent |
| `a34996a` | `083c11b` | M8.A: default speeds walk 2 m/s and run 6 m/s |
| `3bd3d3b` | `6655307` | Agent docs: describe the speed check as the allowance it is |
| `9d400c2` | `5384de6` | Merge master into M9.A |
| `0144234` | `d3dce27` | M9.A done: scripter tests pass against a real server; transcript taken |
| `76c2eea` | `3ea1747` | M8.B (client): walk 2 m/s as a brisk walk, run 6 m/s as a run, Caps Lock run lock, Run in  |
| `997de18` | `7811267` | Merge branch 'worktree-agent-ac8d74fd11926ec22' |
| `30a7e4b` | `06a706b` | M8 and M9 merged and checked; README pointer to the scripter |
| `325f3f3` | `6febadf` | README: pictures and clip retaken from the current build |
| `f2951e6` | `96251e0` | README: a Mad Tea-Party section with its own clip and four pictures |
| `f6e3c36` | `c195284` | TODO: M7 polish line ticked |
| `8d40315` | `1bd6a9b` | M8 done: walk and run play-tested, speeds kept |
| `49dd72b` | `e143bdf` | TODO: note the undecided GPU-over-RDP option (VirtualGL) |
| `ba83f21` | `7a679e8` | Plan M10: scripter refinements (SPEC 17.2a) and client flaws |
| `a8dfd91` | `9abe8c7` | M10.A: scripter refinements (SPEC 17.2a) |
| `7a6155e` | `060899c` | M10.B: crowded floating text stays readable, the narrow build panel's flags row, low seats |
| `9d67256` | `7a2c81c` | Merge branch 'worktree-agent-a40baab91772c3a3e' |
| `85fdb81` | `3b04dbe` | M10 done: scripter refinements and client flaws merged and checked; in-world picture retak |
| `dddd8f1` | `77ad113` | Plan M11: water objects (SPEC 18), avatar looks, floating labels |
| `0b604b9` | `1a49ea4` | M11.A: water objects (SPEC 18) and Appearance.outfit |
| `4f6fd47` | `2a3a1c7` | M11.B: feet on a low seat stop short of solid things in front (SPEC 5.2); outfit catalogue |
| `4184f76` | `27aca07` | M11.B: long hair lies flat against a seat back instead of sinking into it |
| `be8ede3` | `69c4c83` | M11.B: outfits per body preset with an editor row, hair styles afro and braid, flatter hai |
| `aad565b` | `1c7e6fe` | M11.C: leader lines from moved labels and markers, more room before a label hides |
| `62d7c08` | `df0c89c` | Merge branch 'worktree-agent-a12f3ae53db97d2cf' |
| `3937a98` | `4901aca` | M11 done: water objects, avatar looks and floating labels merged and checked |
| `72078da` | `568f027` | Agents: --ollama runs the scripter and the greeter on a local model, no API key |
| `e3862ce` | `8cf2e4c` | Propose inventory and wearing (SPEC 19, M12): items, creator permissions, worn scripts |
| `b0d0a91` | `4a35278` | SPEC 19: flags are copy, transfer and modify, open by default; no money |
| `36d66e4` | `187b99a` | Propose on-screen camera controls and a camera reset (SPEC 20, M13) |
| `8c71e16` | `86bb3be` | SPEC 20: a CAD-style view cube in place of the arrow pad |
| `efd2320` | `980456d` | M13.A: view cube and camera keys |
| `048298f` | `8f77917` | M13 done: view cube tried on a touchpad and approved |
| `b1fc15c` | `7bc1f34` | M11.C: leader lines are a light core on a dark edge, a little wider and more opaque |
| `4c52a27` | `52819b1` | Women's shorts and skirt outfits wear low shoes with the sock shaft cut off, no boot shaft |
| `d55565a` | `27b8c2e` | Formal jacket: shirt and tie are their own mesh and material, the top colour tints the jac |
| `a3de841` | `1052644` | Afro hair lights as one smooth shape (radial normals, closed texture holes); male short ha |
| `7221e9e` | `ad64487` | Merge branch 'worktree-agent-a0dd1c388786a193d' |
| `4333af1` | `452cf6c` | M12.A coordinator: linked groups in the protocol and the world |
| `a162a04` | `5ace967` | M12.A client: linked groups in build mode (select, move, delete, duplicate, link, unlink) |
| `0ea89ca` | `d6bc2f8` | M12.A: the client reads the linked group of each object |
| `29a3143` | `a0c2186` | M12.B coordinator: inventory in the protocol, tv-world, tv-store (migration 6) and tv-serv |
| `1b683ff` | `b1c8c0a` | M12.B agent tools: inventory_list, inventory_take, inventory_place, inventory_rename, inve |
| `111eed0` | `9a3d551` | M12.B client: inventory panel, take into inventory in build mode, place/rename/delete |
| `e28b642` | `04ea5ca` | Merge branch 'worktree-agent-ae236eb94012785ed' |
| `c356297` | `616cad7` | M12.B done: inventory on the server, client panel and agent tools; checks pass |
| `0f5661c` | `749e14c` | M12.C coordinator: item flags (copy, transfer, modify), giving and flags in the protocol,  |
| `6108257` | `7b0a044` | M12.C: placed copies of a modify-off item are locked, so only the creator can edit them |
| `e318e9b` | `e5ce6be` | M12.C agent tools: inventory_give, inventory_set_flags, and flags in inventory_list |
| `5eacd5f` | `846bca5` | M12.C client: item rights, give and set-rights in the inventory panel |
| `7f06485` | `10872ad` | Merge branch 'worktree-agent-a609562f7502ae2e6' |
| `2cc9bbc` | `b0d2a6f` | M12.C done: item flags, giving and flags in the server, the panel and the agent tools; che |
| `16a94bf` | `45a48f6` | M12.D coordinator: wearing in the protocol, tv-world, the store (migration 8) and the serv |
| `a2e95e2` | `91bf1f4` | M12.D agent tools: inventory_wear, inventory_take_off, inventory_fit, worn state in invent |
| `6a8e97e` | `23e63ec` | M12.D client: wear, take off and adjust worn items; every avatar draws what it wears on it |
| `ce37857` | `c963f75` | Merge branch 'worktree-agent-af4cf211d41695bbd' |
| `bb5ee84` | `4621b15` | M12.D done: wearing in the server, drawn worn items, the panel and the agent tools; checks |
| `1afcd64` | `ca0d53a` | M12.E coordinator: scripts on items and worn items in the protocol, tv-world, tv-store (mi |
| `dd2a59f` | `47061d9` | M12.E agent tools: inventory_script_get, inventory_script_set, inventory_run_while_worn_se |
| `cf02662` | `67158a3` | M12.E client: Script editor, Runs while worn toggle and world switch note in the inventory |
| `956dd94` | `6ce9516` | Merge branch 'worktree-agent-a03e45a74ced29437' |
| `8038d41` | `5fb251c` | M12.E client: click touchable worn items; trigger colliders on their shapes, ObjectTouch w |
| `21299f8` | `c41b0a5` | M12.E done: scripts on items and worn items, on_wear and on_take_off, touch on worn items; |
| `13a1339` | `ff4ca4e` | M12.F docs: SPEC 19 as built, inventory tools in the tv-mcp README, inventory and wearing  |
| `611d142` | `1ce60bd` | M12.F done: integration; the player builds with the server bundled, checks pass |
| `0ee38f2` | `cdaa366` | TODO: tick M12.A; mark M12 as built |
| `11d3e43` | `2456b0e` | Add --demo-inventory to the player |
| `931b013` | `b075f65` | Inventory: wrap item buttons onto their own lines |
| `150b054` | `cf2d22b` | Inventory: Enter saves a rename |
| `c3a0173` | `dce5477` | Inventory: hide the list while a dialog is open |
| `9890fc0` | `5381dbc` | Inventory: one line per item, details open on click |
| `2ef8b65` | `17db3ad` | Inventory: search box filters the items by name |
| `76a9496` | `d7c7c1d` | Inventory: delete icon on the name line, opens the popup only |
| `fae784b` | `bbee026` | Inventory: brighter hint text and search label |
| `d442108` | `403cac6` | Inventory: Give waits until a worn item is taken off |
| `87b74e6` | `a3a20b8` | Inventory: item buttons on two lines with spacing |
| `70ac613` | `2eedf61` | Inventory: Adjust checks the fit range in the dialog |
| `425f95f` | `255fe9b` | Inventory: script editor is tall enough for many lines |
| `a8b2c68` | `ab4eaf8` | Inventory: Place puts copies on the ground |
| `133b296` | `cd12882` | Inventory: search says how many items it shows |
| `46a5743` | `69d271a` | Build: undo of link and unlink |
| `a3b0dd4` | `2bbe004` | Build: undo of duplicating a group |
| `c2e8666` | `aa8313d` | Build: rotate and scale a linked group |
| `5098c2c` | `9515563` | Build: undo of a group delete links the members again |
| `e123caf` | `326f551` | Avatars: fuller beard |
| `9bf893e` | `ca8b80c` | Docs: image mapping on built objects is a backlog item |
| `06c7954` | `5355019` | Docs: the Outfit row was checked in the player |
| `e75bb9b` | `1ff78c2` | Items: a script for each scripted member of a group |
| `1b5eb96` | `825942b` | Client: scripted objects can be taken |
| `67e7b46` | `a21c25a` | README: download section, and undo of a scripted delete keeps the script |
| `9ec8300` | `de9f643` | Camera: follow behind a walking avatar |
| `0931f51` | `1db316f` | Image mapping: assets and textured objects (SPEC 21) |
| `492c9cd` | `68b3226` | Meshes: GLB assets and mesh objects (SPEC 22) |
| `d934068` | `9fa0b85` | Gallery: build scripts, images and the Pietà mesh |
| `df1d4b1` | `4d9ab01` | Gallery: a bronze ting vessel, and a general scan-to-GLB script |
| `93540e4` | `adb273e` | Gallery: Guanyin, baboon and owl vessel replace the image sculptures |
| `f7a0fc4` | `446fff6` | Gallery: museum plaques beside every work instead of floating labels |
| `e3a8f15` | `a0be63b` | Gallery: clicking a plaque reads it into local chat |
| `b2872b5` | `469b8c9` | Gallery: larger, darker credit line on the plaques |
| `002554d` | `f1b4ff3` | World: an object update keeps its image and mesh |
| `b798302` | `b71ea0d` | README: the gallery, with a clip of AI visitors walking the room |
| `2a13ea1` | `9c6ea62` | README: the gallery clip is a walking tour of every work |
| `c617a82` | `76e9394` | Split the two largest files by concern |
| `902fad4` | `2c3cf54` | Skill: /lint-n-test lints the files and runs all tests |
| `3eb9bc8` | `d008c03` | Host: locator tests stop walking up at their sandbox; shellcheck fix |
| `4750f06` | `5460a89` | Lint: clear the remaining shellcheck warnings and ruff findings |
| `4dc4d94` | `4bd6994` | World: split FloatingText.cs into one file per part |
| `4339dc5` | `193ce87` | Tests: wait for a child's whole output, not one more second |
| `eff4330` | `f87b2e1` | Server: split convert.rs by direction |
| `e634ead` | `9f89b94` | tv-cli: split smoke.rs by topic |
| `0bb761e` | `0770886` | Server: move the three largest unit-test blocks into tests.rs files |
| `57b362e` | `c1d0a97` | Tests: cover mesh assets on the client and the server's GLB checks |
| `49fecef` | `d02a079` | Session: leaving a world forgets its images and meshes |
| `89e118a` | `2760606` | Docs: image mapping and meshes are done; milestone M14 lists them and the gallery |
| `d8fec1f` | `aee0120` | Host: a worktree uses its own server build, not the checkout around it |
| `c4773ba` | `09655f7` | World: a MoveTo stops at solid objects |
| `eec11bc` | `429cd5e` | Gallery: visitors walk round what now stops them |
| `f9aa9ed` | `09d5bf2` | World: walks find their way and stand on what is built |
| `3d3179c` | `f774bb1` | Gallery: new arrivals appear in the front aisle, not inside the Pietà |
| `83305cc` | `89925a8` | World: flights go over or round what is in their way |
| `4d4c31a` | `1c0913b` | World: a reported move through a solid object is corrected |
| `b53113f` | `9e902fe` | TODO: the M7 hair-in-chair-backs exception was fixed in M11.B |
| `b248cfa` | `8e35678` | Avatars: short hair and the beard as shells with their cards baked on |
| `90e06a4` | `9f671c3` | Terrain, server half (M15.A): height maps, walking and flying on hills |
| `d7ea63d` | `78eab10` | Terrain, client half (M15.B): the ground is built from the height map |
| `0e38b46` | `4ee5530` | Terrain, agents and docs (M15.C): agents walk onto the hills |
| `8b5d269` | `4104ea9` | Terrain (M15.D): the world's border follows the ground |
| `1a213c5` | `f2b4ee7` | TODO: the 2026-11-28 play-test notes were fixed in M7.B, M10.B and M11.C |
| `b5ea5e9` | `e654567` | Terrain: a see-through sea over the sea bed |
| `4a29347` | `3e7c831` | SPEC 24: shaping the ground from inside the world, designed and deferred |
| `865f45e` | `a1096d0` | Repairs: record the baseline and regression fixtures |
| `47ff34c` | `448a5ae` | Meshes: validate bounded GLB structure before accepting uploads |
| `da9f9d4` | `d062a48` | Meshes: bound client decoding and release replaced resources |
| `c11e23a` | `b1af1cc` | Meshes: verify sessions recover from invalid stored models |
| `e617703` | `06d209b` | World: make group duplication atomic on refusal |
| `f647e74` | `29f7497` | Inventory: establish compatible object origin contracts |
| `e5ba0fd` | `bbf5721` | Inventory: persist placed origin and migrate legacy objects |
| `fb09b28` | `1d8924c` | Inventory: preserve origin and enforce lifecycle restrictions |
| `f769d18` | `f59ddd4` | Inventory: reflect preserved permissions in clients and agents |
| `1c28652` | `2582ebe` | Repairs R4: one scheduler fetches every scene asset |
| `a3ffcdb` | `5f42631` | Repairs R5.1: serve the terrain the server walks on |
| `8d129bb` | `6fd2d21` | Repairs R5.2: every terrain consumer agrees on the served map |
| `5d1233b` | `89e1e83` | Repairs R6: docs match the repaired behaviour |
| `d89f2d7` | `937ce16` | Repairs R7.1: automated integration passes on 5d1233b |
| `6c9135f` | `38d02f1` | Build panel: upload a picture and set it on an object (M16) |
| `f74a601` | `aeab7fb` | Build panel: set a picture on an object (M16.B, M16.C) |
| `d73c694` | `89b11be` | Review pictures: seated avatar and hills meeting the sea (R7.2 evidence) |
| `eee85e0` | `c6a8d3e` | Repairs R7.2: real-input pass on the display (evidence, not ticked) |
| `b809a91` | `fefc262` | R7.3: 10,000-object frame-time test and measured results |
| `ad5b00d` | `027b708` | R7.4: seated outfit review pictures and open outfit defects |
| `62661cc` | `5ed5451` | R7.2: outfits are drawn; their open defects are tracked in R7.4 |
| `73a1f03` | `7f1b06b` | R7.2: swim check in the pond fails; open R7.5 |
| `307878e` | `4952e9d` | HUD: the mode badge shows Swim in open water |
| `d3be423` | `664f4a8` | HUD: Swim badge uses a water teal; R7.5 notes the swim body |
| `21ba4c2` | `aae471e` | R7.4: skirt hem weights softened for seated poses; formal outfit explained |
| `37becda` | `aab3139` | R7.4: seated outfit pictures show only the seated avatar |
| `a561739` | `00b7560` | R7.4: side views of each seated outfit; item closed |
| `84da896` | `3f1b82c` | R7.5: swimming uses the library's swim clips |
| `b817c3e` | `0d9067e` | R7.6: Escape closes Build mode before the menu opens |
| `7f9367c` | `6b35a55` | Host tests: a listen timeout reports the server's state and log |
| `487fced` | `e3361e1` | R3.2: a no-transfer copy stays with the object's owner |
| `27a4376` | `6e69ab5` | Docs: spec and TODO for the review's remaining fixes |
| `512fbd0` | `e35577b` | V1-V4: one model and image validation on server and client |
| `dfd35bb` | `5b28277` | P1: linking checks the member left alone; flag changes announce worn; clearer refusals |
| `2fcb0ca` | `22f53f4` | P2: one item/origin conversion, named origin columns, ObjectInfo stripping test |
| `fc8e75a` | `2f9aed1` | P1 tests: rustfmt |
| `aedfd8b` | `756b954` | Merge branch 'review-fixes-p' into review-fixes-wave1 |
| `d94a286` | `69d5354` | P1: test that a mixed-group take shows the server's explanation |
| `a043874` | `c89dcfd` | A1: the fetch scheduler keeps its limits across resets and failures |
| `cb10629` | `847457b` | E1: session tests for the R4.2 claims that had none |
| `d04d7c1` | `03100fa` | Merge branch 'review-fixes-a' into review-fixes-wave1 |
| `4e59cb6` | `66661a4` | Review fixes: record wave 1 evidence (V1-V4, P1-P2, A1, E1) |
| `64d99af` | `4a028b8` | T1: terrain probes at cell-edge middles and in both triangles; tolerances justified |
| `0ac811d` | `cb85156` | B1: record a create's undo when its origin is known; gate duplicate like the server |
| `f8a3a1e` | `e1ed746` | Merge branch 'review-fixes-b' into review-fixes-wave1 |
| `d12d676` | `b723296` | R1: review pictures cover all 12 bodies and assert what they show |
| `992ccbc` | `f0205fa` | Merge branch 'review-fixes-r' into review-fixes-wave1 |
| `5b6b78a` | `e9cfefd` | D1: dated corrections for the review fixes; package records its revision |
| `81a690a` | `264403d` | Z1: record the integration results of the review fixes |
| `78ac451` | `f92d398` | E1: tick it; terrain priority is proven at the scheduler |
| `b7c178f` | `4bccfe8` | Z1: tick it; fix the ObjectInfo stripping test's proto parser |
| `1734a96` | `6d2647d` | Docs: spec and TODO for the review follow-up (A1-A7) |
| `7884da1` | `461ac71` | P2: acknowledge an upload only after the database commits |
| `ab9f896` | `aeec2b2` | T1: isolate parallel CLI fixture worlds |
| `65ffb4c` | `814ff89` | Merge branch 'followup-t1' into followup-wave1 |
| `bf48b98` | `320ba25` | E1: verify 100 referenced assets against the real Rust server |
| `66c1364` | `6e17405` | Merge branch 'followup-e1' into followup-wave1 |
| `b9f2655` | `c0a1693` | Server: install the shutdown handlers before printing the ready line |
| `3a47e0d` | `1a6054b` | Merge branch 'followup-sigterm' into followup-wave1 |
| `746df0b` | `9048a31` | U1: guarded delete for undo and redo (frozen-contract addition, approved) |
| `39968e3` | `4e5119f` | Merge branch 'followup-u1' into followup-wave1 |
| `5ad1105` | `dcb7ffd` | Review follow-up: record wave 1 evidence (U1, P2, T1, E1) |
| `fd452d6` | `190b656` | Client undo/redo deletes through the guarded request (U2) |
| `789dcc8` | `3834bd2` | Commit scripted take, place and give in one transaction |
| `48c2346` | `86c0699` | Merge branch 'followup-p1' into followup-wave2 |
| `f69e409` | `5b0d161` | Add scene profiling test for G1 (measurement only) |
| `1f3439d` | `60fb0a0` | Merge branch 'followup-g1' into followup-wave2 |
| `33f9a90` | `f60a5ee` | Docs: spec and TODO for the follow-up findings |
| `b2f105c` | `015243c` | Review follow-up: record wave 2 evidence (U2, P1) and G1 profiling |
| `a5e293d` | `764d390` | Docs: origin, per-member scripts and the guarded delete (D1) |
| `d512857` | `c68cbc5` | Docs: add coverage gaps K9-K12 and tasks V1-V4 to the findings plan |
| `20383a7` | `a8ae67e` | Benchmark renders once per frame; add a player runner and docs/BENCHMARK.md (H1, H2) |
| `64b88a6` | `6629f9e` | Benchmark: refuse a loaded machine; record H1/H2 evidence |
| `e6bad06` | `ed0766f` | Findings H1: record the quiet benchmark baseline |
| `9444178` | `43d306b` | Batch plain objects: keep pictures in shared materials, not property blocks (B1) |
| `b90efe5` | `8546eac` | B1 tests: count draws from the engine's render; add a pictured-objects review picture |
| `eb1aa1d` | `e6901e6` | Findings B1: record evidence and tick |
| `e7e3914` | `337bbe0` | Benchmark: mixed variant with pictures and models, a picture of the view, richer profile d |
| `e5f62ed` | `032c5dc` | PC render pipeline: no depth texture, no opaque texture |
| `077364b` | `9c7aa3c` | PC renderer: remove screen-space ambient occlusion (needs the user's acceptance) |
| `3f9e076` | `461cb28` | Sort glass in distance bands so it instances |
| `f564a19` | `5640905` | Revert "PC renderer: remove screen-space ambient occlusion (needs the user's acceptance)" |
| `315dba2` | `b5c67d8` | Ambient occlusion as a client setting, off by default |
| `898dd76` | `b014bc0` | Findings B2: record the evidence and tick it |
| `9309480` | `b8849fa` | Merge findings-b2: trim the remaining render cost (60 fps met) |
| `321aac2` | `e3cacab` | Close B3 (not needed) and tick G1: 60 fps met |
| `f494de7` | `88c9267` | Log each scripted inventory move's pause and world clone time |
| `3089631` | `6c01016` | L1: record the transition pause and clone measurements and tick it |
| `67ce908` | `d0dd984` | Merge findings-l1: log and measure the inventory-move pause |
| `b7a6c01` | `d859a29` | Findings: record the decision on L1's clone (option a) and add L1a |
| `c034e74` | `d0c0599` | L1a: design note for preview and commit in tv-world (awaiting approval) |
| `07002c3` | `5dcf520` | L1a: design approved; record the decisions and add L1b (Q3 fix) |
| `5d5703f` | `5b0db28` | L1b: nothing writes the world while a transition is pending |
| `eb3631c` | `fd7c071` | Merge findings-l1b: nothing writes the world while a transition is pending |
| `f0a4308` | `ecea054` | L1a step 1: write-counting containers with per-entry revisions; incremental collision grid |
| `61aca69` | `61e7eb4` | Merge findings-l1a-step1: revisions and the incremental collision grid |
| `9ef53af` | `de56f3a` | L1a step 2: Draft, Preview, commit and the stale check; first commands ported |
| `0b4ee94` | `87e4a8a` | L1a step 2: equivalence test against legacy_apply, stale tests, progress note |
| `0188b63` | `c1de796` | Merge findings-l1a-step2: draft, preview and commit; first commands ported |
| `6631518` | `d7e2e92` | L1a step 3a + 3e: linking, duplicate, chat history, observe and admin through preview and  |
| `bd94f18` | `75c8cea` | Merge findings-l1a-3a: linking, duplicate, chat history, observe and admin through preview |
| `8a05bbf` | `2afe332` | L1a step 3c: scripting, touch and sitting through preview and commit |
| `b839965` | `26d20df` | Merge findings-l1a-3c: scripting, touch and sitting through preview and commit |
| `8e99f73` | `68afa96` | L1a step 3b: inventory commands through preview and commit |
| `b68fc97` | `456f35f` | Merge findings-l1a-3b: inventory commands through preview and commit |
| `ece1754` | `a75428c` | L1a: run-while-worn uses the shared script_item check; equivalence doc |
| `c3f39d1` | `929247a` | L1a: retained chat counts its changes; ChatHistory records a Chat read |
| `395e435` | `8363540` | L1a step 3d: movement (AvatarState, MoveTo, Stop) through preview and commit |
| `8dcfff5` | `e018850` | Merge findings-l1a-3d: movement through preview and commit |
| `b9f9ab0` | `cf904ce` | L1a step 4: apply is preview + commit only; host calls through the draft; preview API publ |
| `451a854` | `75c5355` | Merge findings-l1a-step4: apply is preview + commit only; host calls through the draft; pr |
| `24c4ded` | `eb863d2` | L1a step 5: hub keeps a Preview instead of a cloned world; SaveBatch::from_preview; stale- |
| `097c795` | `cd47cc5` | Merge findings-l1a-step5: hub keeps a Preview; SaveBatch::from_preview; stale-commit repai |
| `2e07a8c` | `12adcc4` | L1a: transition_holds module comment describes the preview, not the copy |
| `38e2d5c` | `eade408` | L1a step 6: re-run L1's measurement (pause 0.74 ms, preview 0.24 ms); diagnose the preview |
| `9a2011b` | `2e9c043` | Merge findings-l1a-step6: L1a measurement recorded; add L1c |
| `741f54f` | `368bbc5` | L1c: ObjectMap indexes link groups and counts scripted objects; draft group_of and scripte |
| `f7d9961` | `d3ba486` | Merge findings-l1c: link-group index and scripted count instead of scans |
| `e2582b4` | `dcf053a` | L2: store jobs catch panics; a watchdog ends upload and transition waits; late commits are |
| `c709662` | `c3dece6` | Merge findings-l2: store jobs catch panics; watchdog on upload and transition waits; late  |
| `0846c0d` | `5e15a69` | V1: storage-fault tests for the write-behind inventory paths; failed script writes are ret |
| `8459f9d` | `70e9c3e` | Merge findings-v1: storage-fault tests for write-behind inventory paths; failed script wri |
| `be68d13` | `1ed3c10` | V1a: bounded final save with retries; every shutdown store wait bounded; exit non-zero lis |
| `db55cdb` | `94800ca` | Merge findings-v1a: bounded final save with retries; exit non-zero listing what was lost |
| `34ebdf1` | `8cc0a7d` | L3: an unanswered guarded delete waits for an Observe barrier or a fresh snapshot before d |
| `6c065cd` | `ed691e9` | Merge findings-l3: unanswered guarded deletes settle on a barrier; refusals mapped by code |
| `c4d4ef2` | `cb27c43` | L4: guarded-undo live tests settle on an Observe round trip, one reaches the server's guar |
| `d3d06be` | `e430756` | Merge findings-l4: guarded-undo live tests settle on a round trip and reach the server's g |
| `ccd9f9f` | `979133c` | L5: live asset test seeds through 12 builders in parallel (about 5 s, not 2 min) and check |
| `5b3efd8` | `58273d8` | Merge findings-l5: live asset test seeds in parallel (about 13 s, not 2 min) and checks ea |
| `6a5c2b7` | `f63fc0c` | V2: compatibility harness against earlier server builds and earlier clients (scripts/compa |
| `737b3e3` | `d67951e` | Merge findings-v2: compatibility harness against earlier server builds and clients (script |
| `52e15ad` | `aa00f3c` | V3: unit tests for the agent library (agents/tvagent/tests, 128 against a scripted local p |
| `a7350bf` | `6c9a196` | Merge findings-v3: unit tests for the agent library (agents/tvagent/tests, 128 against a s |
| `0a441a4` | `90a3d38` | V4: differential test of the Lua pattern port against stock Lua (12,000 generated calls);  |
| `67ef272` | `9123123` | Merge findings-v4: differential test of the Lua pattern port against stock Lua; two argume |
| `4486583` | `ca0f254` | C1: small clean-ups (internal test hooks, failed duplicate batches dropped, B1 hooks moved |
| `95ab60a` | `7d22564` | Merge findings-c1: small clean-ups (internal test hooks, failed duplicate batches dropped, |
| `ddeb2fe` | `221e233` | Z1: suites verified at 95ab60a and recorded; L6 carried forward; dispositions checked; ben |
| `06f331f` | `6f163be` | Merge findings-z1: suites verified at 95ab60a and recorded; L6 carried forward; dispositio |
| `e6da58c` | `2aab9d8` | Z1: final benchmark at 06f331f matches B2 (plain 9.65-9.72 ms, 0 slow frames; mixed 10.68- |
| `d538706` | `5b8af65` | tv-script: argument errors in the method form numbered as Lua does (s:find({}) is #1; bad  |
| `266c242` | `599ee51` | Review follow-up Z1: suites, package and gallery verified at d538706 (package sha256 985a5 |
| `be37031` | `8caf591` | Fix Unity warnings: PrimData.Origin NonSerialized (UAC1001); FindObjectsByType without sor |
| `b02402e` | `b4d161c` | Merge warnings-fix: PrimData.Origin NonSerialized; FindObjectsByType without sort mode |
| `8ddc57e` | `34c1ed7` | package-linux.sh honours CARGO_TARGET_DIR and tells the player build which server to bundl |
| `149cef7` | `3376fce` | Merge package-target: package-linux.sh honours CARGO_TARGET_DIR; player build bundles TINY |
| `974d422` | `579ded6` | M1/M2: package rebuilt at 149cef7 (sha256 e7a9b268..., 0 player warnings, packaged smoke 2 |
| `02f9bd9` | `4797ecd` | M1 done over RDP from a Chromebook touchpad; windowed player fits the work area and is res |
| `1eb89ce` | `5ef04cd` | Merge window-fit: M1 done; windowed player fits the work area and is resizable |
| `cfd6b6a` | `62736b7` | Reliability review: spec and TODO from the 1eb89ce audit (R1-R4, I1, G1, M2); R4 done: A7  |
| `9e29c24` | `ae50987` | R1: defer periodic saves while a scripted inventory move is pending |
| `5ca7d85` | `296219b` | Merge r1-inventory-saves: periodic saves wait for a pending scripted inventory move |
| `11801a2` | `676e49a` | R2: history unit stays unavailable until its guarded delete settles; success needs the rep |
| `5e417c2` | `75ae526` | Merge r2-guarded-history: a history unit cannot be replayed until its guarded delete settl |
| `d84cbab` | `13b7f94` | Reliability: R1 and R2 done, with evidence |
| `841a4ef` | `0ff7ba2` | R3: track late asset repairs until the store confirms them, retry failures, and settle the |
| `1c544ef` | `41d48a3` | Merge r3-asset-repairs: late asset repairs are tracked, retried and settled before a clean |
| `d0e25a2` | `06dcdf3` | Reliability: R3 done, with evidence |
| `97a54f7` | `73bfc99` | Reliability: I1 done at d0e25a2 (check 1019, EditMode 890, PlayMode 445/21, Python, compat |
| `15dea1c` | `988fbe9` | Split hub.rs into fanout, transitions, assets, persist and admin submodules (pure move) |
| `3a9615a` | `26f3e6f` | Merge hub-split: hub.rs split into fanout, transitions, assets, persist and admin submodul |
| `ef63e39` | `543b5fa` | Test coverage: spec and TODO from the 3a9615a survey (T1 admin glue, T2 tv-mcp error-path  |
| `9dd658c` | `ed02f0e` | Test the people-list kick, ban and role glue in the session (T1) |
| `fe1d81d` | `f3b6299` | Merge t1-admin-glue: session tests for the people-list kick, ban and role glue |
| `20c38e5` | `fab4ee5` | T2: audit tv-mcp argument rules and refusals, add error-path tests |
| `e926108` | `62be675` | Merge t2-mcp-errors: tv-mcp argument and refusal audit with error-path tests |
| `4ad7ff4` | `5e90c48` | Test coverage: T1 and T2 done, with evidence; tv-mcp has 32 tools, not 33 |
| `139a1d8` | `417cd1b` | Test coverage: I1 done at 4ad7ff4 (check 1027, EditMode 890, PlayMode 457/21, Python 128/3 |
| `3be959a` | `277340d` | Version 0.2.0: server crates and Unity bundleVersion; AGENT_API reports server 0.2.0 |
| `9ec9c90` | `c36a7ce` | AppImage packaging: scripts/package-appimage.sh wraps the Linux tarball as Tinyverse-<vers |
| `007d1c5` | `d45587f` | Android plan: SPEC_ANDROID and TODO_ANDROID (join-only phone client with build mode by fin |
| `786243d` | `8e2e047` | A2: moving and looking by finger (joystick, look, pinch, fly/up/down buttons, tap) |
| `a1530b2` | `9d2d790` | A1: phone-sized UI. Density-based panel scale, touchscreen input mode with 48 dp targets,  |
| `d0782c9` | `0e29288` | Merge A1 (phone-sized UI) into A2 (moving and looking by finger) |
| `643f6ec` | `24bb061` | Merge android-a1a2: A1 phone-sized UI and A2 moving and looking by finger |
| `dec18b8` | `1608c4c` | Android: A1 and A2 done, with evidence; SPEC_ANDROID 6 states the real desktop scale rule |
| `bad6bf6` | `fd42d05` | Android: application id net.tinyverse.app; test device is the host's Galaxy A54 (shared, d |
| `5b470a4` | `6393874` | A3: build mode by finger. Tap to select and clear, Multi toggle, handles picked by screen  |
| `245735d` | `e82a492` | Merge A3: build mode by finger |
| `946cc0e` | `5317d93` | Android: A3 done, with evidence; SPEC_ANDROID 5: Multi replaces Shift+click |
| `c12d5a9` | `7d9925d` | WearingSessionTests: wait for each worn-item effect instead of a fixed 2 frames, and count |
| `8665baa` | `ad7b5d3` | A0 (up to the APK): Android player settings (net.tinyverse.app, IL2CPP arm64, API 26+, lan |
| `5b6745c` | `d60f776` | Merge a0-apk: Android settings, APK build and phone platform rules |
| `8595a9a` | `362234f` | Android: A0 progress, the APK is built; device steps still open |
| `5d494f5` | `dcb8e5c` | A5: save settings on pause, reconnect or rejoin on resume, keep the screen on in a world |
| `e5f911f` | `00915f5` | A4: uploads through Android's file picker |
| `059a22f` | `3a8327f` | Merge branch 'worktree-agent-aeef05bff994bcb5c' into verify-a4-a5 |
| `8546275` | `b20c9b0` | A4+A5: the file picker's pause does not force a reconnect |
| `12fa425` | `274fc9f` | Merge A4 and A5: Android file picker uploads, background and resume |
| `843f271` | `8205a57` | Android: A4 and A5 progress; A7 for mesh uploads from the build panel |
| `cd6e297` | `318409f` | A7: upload GLB meshes from the build panel (upload half only) |
| `fe95dd3` | `f8f3446` | A7: ObjectUpdate.mesh and the build panel's Mesh field |
| `9aea476` | `3a6e236` | Merge A7: mesh uploads and the Mesh field (ObjectUpdate.mesh) |
| `4f892ac` | `e89ee78` | A1/A2 follow-ups: dp-sized touch controls, 48 dp targets at any UI scale, hidden key hint  |
| `e535174` | `cf604cb` | Keep the UI-scale setting working on a phone: touch targets grow to 48 dp below scale 1 (t |
| `70a2e89` | `fc58353` | Android: the launcher icon |
| `6a5f3d4` | `f41e693` | Merge branch 'a0-apk' into verify-touch-icon |
| `c9ab4c8` | `625f3f3` | Merge the A1/A2 touch-ups and the Android launcher icon |
| `3bd31f8` | `9497e58` | TODO: M17, split WorldSession into glue classes (refactor) |
| `11785a2` | `762bb43` | M17: move the HUD into HudGlue; add ISessionView, Subscriptions and SessionRequests |
| `5f780f8` | `dbe7cef` | M17: move asset fetching into AssetGlue |
| `7983a3f` | `3962bc6` | M17: move uploads and the file picker into UploadGlue |
| `662b90f` | `4c08ba3` | M17: move seats into SeatGlue |
| `e585202` | `fd90352` | M17: move touchscreen controls and build by finger into TouchscreenGlue |
| `907b53f` | `9f3059b` | M17: move touching and scripts into ScriptGlue |
| `d33c41a` | `a3617f9` | M17: move build mode into BuildGlue and GuardedDeleteGlue |
| `a802bd0` | `deaf85c` | M17: move the inventory panel into InventoryGlue; worn items stay with the avatars |
| `f64bcfd` | `193ef93` | M17: move terrain and water into TerrainGlue; WorldSession is one file |
| `f6c2d0b` | `4d935c1` | Merge M17.A: split WorldSession into glue classes |
| `ec45702` | `e44332f` | TODO: M17.A done |
| `15a3f41` | `674dc49` | check.sh: build without the incremental cache (keeps server/target near 7 GB, not 14) |
| `3634217` | `9014518` | TODO: record A7, the touch follow-ups and the launcher icon; Mobile clients points to TODO |
| `cbe9289` | `deee324` | M17.B: move echo tracking into BuildEchoes |
| `73cd234` | `e900b6d` | M17.B: move selection into BuildSelection |
| `ae9bf38` | `6e84b9a` | M17.B: move gizmo layout into BuildGizmo |
| `bfb07d7` | `b7b196e` | M17.B: move the handle drag into BuildDrag |
| `6515f07` | `47c1227` | M17.B: move the preview and placement into BuildPlacement |
| `d5df657` | `9838968` | M17.B: move selection edits, delete, take and link into BuildEdits |
| `dedc05c` | `edcd13e` | M17.B: move duplicate bookkeeping into BuildDuplicates |
| `0e38bab` | `3afcb13` | M17.B: move undo replay and server replies into BuildHistoryBridge |
| `d9ee93b` | `9454946` | M17.B: move the per-frame input step into BuildInputHandler |
| `ac0846d` | `9f40c2d` | M17.B: BuildController is one file (registry callbacks folded in) |
| `5eed036` | `f1c8907` | M17.B: restore message strings that the moves had rewritten |
| `1d08881` | `32c1886` | Merge M17.B: split BuildController into helper classes |
| `edebda6` | `e06cc42` | M17.B: move shared helpers into cli/common.rs |
| `daa111a` | `a0e137b` | M17.B: move smoke command into cli/smoke.rs |
| `b73372c` | `bf8c5e8` | M17.B: move bot commands into cli/bot.rs |
| `b6c1e10` | `04fbfd6` | M17.B: move asset commands into cli/asset.rs |
| `f1a93f5` | `8206010` | M17.B: move script commands into cli/script.rs |
| `6811cc2` | `8a55d30` | M17.B: move connect, say and look into cli/session.rs |
| `994824d` | `408ba54` | M17.B: move sit and stand into cli/seat.rs |
| `4e98a37` | `d2acd4b` | M17.B: move object commands into cli/objects.rs; argument tests into cli/tests.rs |
| `3c8d471` | `0fdf174` | Merge M17.B: split tv-cli's cli.rs into one module per command group |
| `e03905c` | `af5d7a6` | TODO: M17.B done |
| `f3981ec` | `59faee6` | D1: the phone keyboard's Done sends chat once, as Enter does; dismissing it keeps the draf |
| `873b743` | `5b3cad3` | D2: rejoin once when the paused session gives up around a long resume; never after Leave,  |
| `418fe17` | `34c361a` | D3: in a phone sheet, scroll the focused field above the keyboard, let the one-row selecti |
| `91e3dac` | `eefe318` | D6: claim an upload's reply after its seq is assigned, so a refusal shows once, in the pan |
| `6ccadee` | `4665e95` | D7: SPEC_ANDROID records the approved ObjectUpdate.mesh exception, the Mesh field and both |
| `2f0fd2a` | `7fd0218` | D8: a failed picker copy (open, read or close) deletes its file and folder; a desktop JDK  |
| `db88501` | `2cb31e5` | Merge D1-D3, D6-D8: Android review fixes from the phone test |
| `7399df4` | `13472e7` | Android review: add the December 9 audit's spec and TODO, with progress on D1-D3 and D6-D8 |
| `e49ed21` | `ae88001` | D3: test focus moving between sheet fields, the sheet's height coming back, safe-area inse |
| `4244ad5` | `3399447` | D6, D8: test an upload that times out or loses its connection, and choosing again after a  |
| `983f62e` | `988277a` | D4: 2x MSAA on the Mobile quality level |
| `9fd01ff` | `9545343` | D4: cap a phone at 60 fps, 30 with the battery saver on, rechecked on focus and every 5 s; |
| `1dae9fd` | `44eb27d` | D3: the Appearance title keeps its height on a short phone sheet instead of being squeezed |
| `c88b567` | `6ac32f2` | D3: the screenshot tour also shoots chat, Build (tools, Properties, a field above a keyboa |
| `c720ea4` | `1893368` | Android review TODO: D3, D4, D6 and D8 progress, with the Linux player captures |
| `84b4d8c` | `6053081` | D3: on a phone the status bar ends left of an open sheet, its shortcut buttons on a second |
| `6e12940` | `0bb45e0` | Android review TODO: the status bar beside a sheet |
| `35b0dc2` | `de2ef05` | Merge android-review-2: D3 tests, captures and phone layout fixes, D4 mobile profile and f |
| `c1604e6` | `0f82700` | UI style: every colour and font size comes from Theme.uss; the selection bar is a neutral  |
| `a9a7d2c` | `1a85300` | UI style: the AI badge above an avatar uses the UI's AI purple, as the people list and cha |
| `1d8c964` | `dbe638e` | UI style: a palette of thirteen colours at fixed strengths (5-100%), replacing 54 near-dup |
| `ec1f0d1` | `64577fb` | Merge ui-style-audit: a thirteen-colour palette at fixed strengths, every colour and font  |
| `f1f7a38` | `1d0f583` | UI style: palette strengths look as named in linear colour space (white at 5% on a panel w |
| `cf9bba6` | `9c54c81` | Merge ui-gamma: palette strengths look as named in linear colour space |
| `8c60313` | `23552f0` | Build by finger: a tap that lands and lifts between two polls places or selects (it was dr |
| `bd75fc6` | `b9f8613` | Phone UI: Back (Escape) keeps touchscreen mode; drop-down lists wear the theme and touch s |
| `396a7fe` | `2929b8a` | Phone UI: a drop-down row's tick is level with its label; in a sheet the selection bar's n |
| `08c9c60` | `c3c98a8` | Phone UI: keys while a text field has focus keep touchscreen mode (the on-screen keyboard  |
| `928f2e9` | `ae3d231` | Session log: a lost connection logs why (Android cuts a backgrounded app's network, so eve |
| `23b640d` | `662e736` | Android review TODO: December 10 phone results (D1 done; D3 and D8 phone boxes; D2, D4, D8 |
| `4b54c7f` | `b82a084` | Android review TODO: D2 done (lock/unlock rejoins on the A54) |
| `bd9cdf3` | `05dc76f` | Build by finger: a lift already there at the first poll, or after a pause in polling, is a |
| `560f5fc` | `c2c74bc` | Build touch tests: a quick tap lands while build mode is already polling, as in the app |
| `eacdd06` | `678cbbb` | Session tests: worn-item colliders are waited for, not counted after three frames (flaky u |
| `2278cea` | `81a5148` | Merge phone-fixes: finger taps in build mode, Back and drop-downs on a phone, keys in focu |
| `3e5a14d` | `41d9cd1` | Android review TODO: D4 phone measurements (town and 10,000 objects at the 60 fps cap on V |
| `6ff9caa` | `5b6a196` | Merge android-d4: D4 phone measurements |
| `159b63a` | `de51d10` | Android review TODO: D8 cloud-provider pick skipped for now |
| `e7ec3ce` | `5f89f07` | Android review TODO: D4 done (gizmo on Vulkan and GLES3); D8 phone half of uploads, octet- |
| `0471f96` | `2707c73` | Merge android-phone-d4-d8: D4 done, D8 phone upload checks, three findings |
| `d104fe1` | `d74d5fa` | Net: word a failed connect (refused, unreachable, timed out) instead of "mono-io-layer-err |
| `ba6611e` | `695ec0f` | Build: keep the selection across a reconnect (the phone's file picker drops the connection |
| `275caae` | `6822d17` | Touch: with a sheet open, the joystick zone is 40% of the world left of it, leaving room t |
| `049ad1f` | `df280c9` | Android review TODO: the three December 10 findings fixed (not yet on the phone) |
| `e974aa8` | `342d079` | Script reconnect test: the selection now survives, so the editor reloads the script on the |
| `9535cc5` | `b7f5377` | Merge review-findings: keep the build selection across a reconnect, room to place with a s |
| `643277d` | `4b9bab7` | Build panel: Build, Object and Script tabs in the header replace the selection bar |
| `93c0ba4` | `3a1e405` | Merge build-tabs: Build, Object and Script tabs replace the build panel's selection bar |
| `baa4706` | `5e3aae9` | Android review TODO: the December 10 night fixes and the tabs checked on the A54 |
| `1365240` | `57694b7` | Merge phone-check-dec10: the night fixes and tabs checked on the A54 |
| `225f3db` | `57c70cb` | Phone layout findings: sheet clear of the navigation column, script header aligned, settin |
| `5e65a4f` | `a229b22` | Merge layout-findings: the five older phone layout findings fixed |
| `8e7b17e` | `5748c2a` | Android review TODO: the layout fixes checked on the A54 |
| `50a7260` | `5dc64e4` | Merge phone-check-layout: the layout fixes checked on the A54 |
| `f830552` | `d8f3198` | Script tab on a touchscreen: no caret, so no keyboard, until the code is tapped |
| `56c69fd` | `8d6abf2` | Merge script-tab-keyboard: no keyboard from the Script tab on a touchscreen until the code |
| `a3c09e4` | `0b9991a` | Android review TODO: the Script tab fix checked on the A54; the code editor hidden by the  |
| `43ff1da` | `ac063e6` | Merge phone-check-script-tab: the Script tab fix checked on the A54 |
| `12beb92` | `ce79f13` | Code editor above the keyboard: scroll the sheet, not the editor; fit the editor to the ro |
| `df490dd` | `1cdeeae` | Merge code-editor-keyboard: the code editor fits above the keyboard and follows the caret |
| `58323ad` | `983d463` | Android review TODO: the code editor above the keyboard checked on the A54 |
| `18a1808` | `0fedbe7` | Merge phone-check-code-editor: the code editor fix checked on the A54 |
| `31f8f05` | `5647a85` | Keyboard avoidance: put the sheet back where it was scrolled when the keyboard goes |
| `81a8bb6` | `43b5342` | Merge script-page-scroll: the sheet goes back to where it was scrolled when the keyboard c |
| `391c6b8` | `30afb75` | Android review TODO: the scroll-back fix checked on the A54 |
| `81d2fa2` | `5b782ea` | Merge phone-check-scroll-back: the scroll-back fix checked on the A54 |
| `a882792` | `9d33a44` | D5: two fingers landing together and close pinch across the joystick zone's edge |
| `f243590` | `78d1fc3` | Merge pinch-joystick: D5, a pinch across the joystick zone's edge zooms |
| `e602ba9` | `6956313` | Android review TODO: D5 checked on the A54 |
| `d75f3a5` | `2ebf111` | Merge phone-check-d5: D5 checked on the A54 |
| `91a3f1e` | `a18996e` | A3: a second finger cancels a finger drag or placement before commit |
| `15fdc83` | `7265b07` | Merge finger-cancel: A3, a second finger cancels a finger drag or placement before commit |
| `0f6da70` | `10a5660` | Build input: drop a finger missed lifting when the app lost the screen |
| `b3b196e` | `0ce14d2` | Merge stale-finger: drop a finger missed lifting when the app lost the screen |
| `8f19cf6` | `eb83113` | Android review TODO: A3 checked on the A54, the missed-finger fix, two findings |
| `b567a9e` | `52150a6` | Merge phone-check-a3: A3 done on the A54 |
| `08ea82f` | `74c2fe2` | Touch: a system-cancelled touch puts its build gesture back; hints say tap on a touchscree |
| `c6a07b0` | `db7afcf` | Merge touch-findings: a system-cancelled touch puts its build gesture back; hints say tap  |
| `d0f1c2f` | `89b0d5c` | Build input: know a lift by touch id and start time, so a one-frame tap after another lift |
| `08bb2ed` | `d3732cd` | Merge first-tap: a one-frame tap after another lift counts |
| `94422b4` | `b2c57b2` | Android review TODO: the first-tap fix checked on the A54 |
| `e15dd3d` | `a8946d6` | Merge phone-check-first-tap: the first-tap fix checked on the A54 |
| `688e5d4` | `f0782dd` | Chat: an AI agent's join line waits 3 s, and a quick agent visit shows no join or leave li |
| `5272553` | `217fcfa` | Merge quiet-agent-visits: a quick AI agent visit leaves no join or leave line in chat |
| `2e47659` | `a89910a` | Android review TODO: quiet agent visits checked on the A54 |
| `18c2a25` | `5616a73` | Merge phone-check-agent-visits: quiet agent visits checked on the A54 |
| `08ea602` | `15a00e0` | World: a newcomer arrives beside anyone already standing on the spawn point |
| `055e429` | `718988f` | World: rustfmt the spawn spacing |
| `c5e64b4` | `c489d4b` | World: use FRAC_1_SQRT_2 for the diagonal spawn spots |
| `31ffae2` | `2819d5e` | Tests: start where the server put each avatar, now that newcomers arrive beside the spawn  |
| `232aa0e` | `b894cc9` | Merge spawn-spacing: a newcomer arrives beside anyone already on the spawn point |
| `53715f7` | `09127f5` | Android review TODO: spawn spacing checked on the A54; the look-change finding closed |
| `d16dcdc` | `0aff8ae` | Merge phone-check-spawn: spawn spacing checked on the A54 |
| `07ae550` | `b76a160` | tv-cli connect: leave at the end of stdin; --stay keeps watching |
| `8ac5cbb` | `a3afd13` | Merge cli-connect-eof: tv-cli connect leaves at the end of stdin; --stay keeps watching |
| `1af6e61` | `a6cc791` | Android review TODO: the Connect second-tap finding closed, not reproduced |
| `53072c2` | `99e2c8c` | Merge phone-check-connect-tap: the Connect second-tap finding closed |
| `949508c` | `fdb7c76` | Android build: TINYVERSE_ANDROID_DEVELOPMENT=1 makes a debuggable development build |
| `e4506a1` | `38b49f2` | Rejoin with the last session token; the size refusal no longer quotes a shortened copy's l |
| `7d50940` | `891f052` | Merge reconnect-token: rejoin with the last session token, a size refusal without a shorte |
| `6a1e47d` | `8471b0f` | Android review TODO: the reconnect token fix checked on the A54 |
| `a7e69ed` | `9fff59b` | Merge phone-check-token: the reconnect token fix checked on the A54 |
| `bb5b677` | `f140913` | Android review TODO: D8 done, the Linux upload checks |
| `58e64b8` | `8bb3c02` | Merge d8-linux: D8 done, the Linux upload checks |
| `5b6424b` | `8081323` | A refused value shows the server's reason as the message, not after "That value is not all |
| `dc57ce4` | `a458b5c` | Merge refusal-wording: a refused value shows the server's reason as the message |
| `40c423b` | `7e3faa5` | Android review TODO: the refusal wording checked on the A54 |
| `938cb0c` | `0d8d6e7` | Merge phone-check-wording: the refusal wording checked on the A54 |
| `2dc0e86` | `4255f37` | Android review TODO: the final walkthrough rehearsed on the A54 |
| `26a72b6` | `e8fc3c9` | Merge walkthrough-rehearsal: the final walkthrough rehearsed on the A54 |
| `0f87c5a` | `c453ed8` | A quick rejoin starts where the user left; a leave and return within 8 s shows no lines |
| `8788aa4` | `f2ac8fb` | Merge resume-position: a quick rejoin starts where the user left; a quick leave and return |
| `81aaa3a` | `bb19a1f` | A leave line waits 30 s for the user to come back: long enough to choose a file on a phone |
| `4061297` | `f83cea2` | Merge leave-window: a leave line waits 30 s for the user to come back |
| `00623a0` | `6f11a58` | Android review TODO: the rejoin place and quiet chat checked on the A54 |
| `feafa5c` | `ae7d05e` | Merge phone-check-rejoin: the rejoin place and quiet chat checked on the A54 |
| `5ade711` | `97f3034` | The camera stays out of non-solid objects drawn opaque, such as awnings |
| `8dc0a6e` | `be96476` | Merge camera-awning: the camera stays out of non-solid objects drawn opaque |
| `85904ba` | `2174dab` | A password refusal says whether the password was wrong or missing, without repeating the s |
| `22d3678` | `b62b164` | Merge password-wording: a password refusal says whether it was wrong or missing |
| `556b326` | `ea7785e` | TODO: the camera and password wording fixes checked on the A54 |
| `cec6932` | `a0c17d9` | Merge phone-check-camera-password: the camera and password wording fixes checked on the A5 |
| `4fe4e7e` | `fe02b73` | TODO: Fly checked on the A54 |
| `95e2e78` | `6cb87f6` | Merge phone-check-fly: Fly checked on the A54 |
| `66f95eb` | `bbbb5f9` | On a phone the owner's menu for a person opens inside the people sheet, not off the screen |
| `cc52535` | `66ff4a6` | Merge admin-menu-phone: on a phone the owner's menu opens inside the people sheet |
| `fe545b0` | `94b3783` | TODO: owner admin checked on an emulator |
| `620eeb1` | `acba318` | Merge emu-check-admin: owner admin checked on an emulator |
| `53b26e8` | `4c3a2bf` | TODO: wearing and fitting checked on an emulator, three layout findings |
| `24f52e9` | `d542adf` | Merge emu-check-wearing: wearing and fitting checked on an emulator |
| `8e2aea6` | `4660131` | The inventory's Wear and Adjust dialogs scroll on a short sheet instead of overlapping, an |
| `af03171` | `d12d9ce` | Merge wear-layout: the inventory's Wear and Adjust dialogs scroll on a phone instead of ov |
| `23c08a8` | `5dae420` | Typing in an inventory dialog on a touchscreen: the search field, worn line and the dialog |
| `de9a403` | `3b47709` | TODO: inventory dialogs on the emulator, the large-keyboard fix |
| `404f3bb` | `2cbb036` | Merge inventory-keyboard: typing in an inventory dialog on a touchscreen makes room above  |
| `0bf994f` | `1dcf071` | TODO: appearance and groups checked on an emulator, three findings |
| `8180419` | `0edda9f` | Merge emu-check-appearance-groups: appearance and groups checked on an emulator |
| `b74ab02` | `52db4cb` | Appearance on a phone: Cancel/Done keep their height, step aside while typing a colour; th |
| `046818f` | `a41c226` | Merge appearance-fixes: Cancel/Done keep their height and step aside while typing a colour |
| `9290929` | `957c346` | TODO: the appearance fixes seen on an emulator |
| `f166c68` | `970280c` | Merge emu-check-appearance-fixes: the appearance fixes seen on an emulator |
| `988449b` | `8f17d1d` | TODO: the two-client check done on an emulator, four notes |
| `14c5349` | `061b776` | Merge emu-two-client-check: the two-client check done on an emulator |
| `e55269d` | `9bb67d6` | Connect screen: the recent-worlds hint follows its heading, so an error above them no long |
| `b17047d` | `a26fd3d` | Merge connect-overlap: the recent-worlds hint follows its heading on the Connect screen |
| `31da562` | `f25de39` | Android device checklist for the release walkthrough |
| `53a5904` | `f528f89` | Merge device-checklist: the Android device checklist for the release walkthrough |
| `233e704` | `599c8b5` | With a sheet open, toasts show in the world left of it instead of over the sheet's top |
| `d39b69d` | `2ac171b` | Merge toast-over-sheet: with a sheet open, toasts show left of it |
| `8d413c1` | `dd35780` | With a sheet open, toasts also start below the status bar, clear of its wrapped shortcut b |
| `8532206` | `99b23b7` | Merge toast-below-status: beside a sheet, toasts start below the status bar |
| `6d34d55` | `b624558` | TODO: the Connect and notice fixes seen on an emulator |
| `21a8e80` | `f353895` | Merge emu-check-notices: the Connect and notice fixes seen on an emulator |
| `64afccc` | `b7a340d` | TODO: D8 done, the cloud provider skipped by the user's decision |
| `c0ddd90` | `b9c99df` | Merge d8-done: D8 done, the cloud provider skipped by the user's decision |
| `313baca` | `42aa506` | TODO: D3 captures retaken from master; D3 done with player captures in place of the Device |
| `d8431ff` | `84c2195` | Merge d3-done: D3 captures retaken, D3 done |
| `61edefe` | `ae1112b` | SPEC section 1 and the README for Android |
| `3d0d54d` | `7ae24f9` | TODO: Linux package and smoke pass from master |
| `3a8cc8f` | `45cb0e9` | Merge android-docs: SPEC section 1 and the README for Android, Linux package and smoke fro |
| `16957fe` | `c26e5d2` | TODO: T3 line coverage measured; T5-T7 follow-ups |
| `76c05dd` | `a48f227` | Merge t3-coverage: T3 line coverage measured, T5-T7 follow-ups |
| `6330583` | `0386584` | T5-T7: tests for tv-cli asset, tv-cli message lines and the tv-mcp world model; a no-scrip |
| `5e2a6cb` | `21b701a` | T6, T7: drop needless struct updates clippy refuses |
| `dea95c2` | `34d4618` | Merge coverage-followups: T5-T7 tests; a no-script inventory reply prints its reply tag on |
| `5ca97d7` | `ffc9be7` | Android review follow-up: spec and TODO from the December 12 audit |
| `23a4d8e` | `340adcb` | AR3: unity.sh and both packagers keep a caller's TMPDIR, warn when it is too long for Unit |
| `279546b` | `d842ef2` | TODO: AR3 done |
| `7b3e930` | `3662706` | Merge ar3-tmpdir: AR3, Unity scripts keep a caller's TMPDIR and explain a too-long IPC soc |
| `9c1f1d4` | `fe9fba9` | AR1: a reply to an ended request is dropped quietly, so a late upload refusal reaches neit |
| `e179e85` | `89b4ea1` | TODO: AR1 done |
| `065911a` | `5a63213` | Merge ar1-late-upload-replies: AR1, a late reply to an ended request is dropped quietly |
| `d51a3d1` | `44a3e9e` | AR5: checklist setup adds a touch-test counter fixture near spawn, with checks, and the to |
| `6e6d047` | `9ac3004` | Merge AR5 setup: the Android checklist adds a counter.lua touch fixture to the fresh town |
| `64c4283` | `2d380fe` | AR4: a successful reconnect ends the resume recovery window; a new session or leaving void |
| `6cc8794` | `79d3cfe` | AR4: merge the resume-recovery fix onto master |
| `a4666c1` | `e5bc58f` | TODO: AR4 code part and AR5 setup recorded |
| `1e8b410` | `bf77438` | Merge ar4-resume-recovery: AR4 code part, a successful reconnect ends the resume recovery |
| `37226dc` | `0678d78` | AR2: a returning user's leave is cancelled or announced by event time and stored deadline, |
| `7e36720` | `16d293b` | AR2: merge the join-notice deadline fix onto master |
| `645470c` | `b3c5658` | TODO: AR2 recorded |
| `ae46740` | `bd5b5ae` | TODO: AR2 done |
| `fea4c32` | `2dd3c77` | Merge ar2-join-deadline: AR2, a late return announces the leave first, whatever the tick o |
| `55af7fd` | `47f208e` | AR6: --benchmark-view holds the 10,000-object benchmark camera and logs what renders; a ph |
| `23ee5d5` | `9d38538` | TODO: AR4 and AR5 done on the A54; AR6 measured on Vulkan and GLES3; BENCHMARK: measuring  |
| `18a66c0` | `e6d5645` | TODO: AR6 branch checks |
| `b4f41f0` | `157a5b6` | Merge ar6-benchmark-view: AR6 phone measurements, and a development-build benchmark camera |
| `83e584a` | `5ef7946` | A connect cut off by a network change reads as words, and any other errno Mono leaves unna |
| `53072dc` | `6d87b6d` | Merge fix-socket-error-words: a connect cut off by a network change, or any errno Mono can |
| `092095a` | `84ef7da` | Recent worlds: the tap that dismisses an error beside the list keeps the error's space, so |
| `85db86a` | `6b2b4d2` | Merge fix-recent-worlds-banner: dismissing the error beside Recent worlds keeps the rows s |
| `fc07ecf` | `2770a96` | Docs: the AR7 finger and thumb steps, and how the host makes the release keystore and sign |
| `85e15bc` | `0b62504` | Merge docs-ar7-ar8-guides: the AR7 steps and the release keystore guide |
| `619d342` | `c5e8d9e` | AR7: a thumb resting on the joystick no longer stops the other hand's finger from building |
| `0e52462` | `93d52f3` | Merge fix-resting-thumb-builds: a thumb resting on the joystick no longer blocks the build |
| `2a35365` | `1c282cb` | AR7: on a touchscreen the chat log collapses to its newest lines with a button at its top  |
| `4fe7d97` | `2b79010` | Merge fix-chat-collapse: on a touchscreen the chat log collapses out of the joystick's way |
| `8342c82` | `7055494` | AR7: record the physical session, both fixes and their recheck, and the Linux mouse checks |
| `137a5b0` | `573cea5` | AR7: record the Device Simulator attempt under Xvfb |
| `b1ab2e7` | `1e16abd` | AR7: record the host's approved substitute for the Device Simulator pass; AR7 done |
| `d356747` | `685a84a` | Merge ar7-results: AR7 recorded and done, guide corrected |
| `81499d5` | `32e45fd` | T4: both offline Claude tool-loop suites pass on the real anthropic SDK 2.20.0 (greeter 6, |
| `32204eb` | `59eadd0` | Merge t4-offline-claude: both offline Claude tool-loop suites pass on the real SDK |
| `5108bfb` | `1b369fc` | AR8: record the release candidate 32204eb: signed APK verified, Linux package smoke 23/23, |
| `96702c4` | `6619fd8` | Merge ar8-record: AR8 evidence for candidate 32204eb (signed APK, package smoke, A54 walkt |
| `4ebfcc6` | `1f67e0e` | AR9: task for the AR8 finding that a file pick takes worn items off; host to choose server |
| `3f1d18b` | `7a1ceb2` | Merge ar9-task: AR9, keep worn items through a file-pick reconnect (host to choose the app |
| `0de8726` | `0c69f77` | AR9: a quick rejoin wears again what the avatar wore, with its fits and on_wear, so a phon |
| `926f1f5` | `2bcc6c6` | AR9: record the A54 recheck (two file picks keep the adjusted hat on, seen on Linux) and t |
| `d72a2e7` | `b1f01fa` | Merge ar9-keep-worn: AR9, a quick rejoin wears again what the avatar wore (fits, on_wear), |
| `6e021e7` | `e9e6040` | G1: record the quiet 3-run benchmark at d72a2e7 (means 9.73-9.80 ms, p95 10.87-11.00 ms, 0 |
| `35cd12f` | `9a64891` | Merge g1-record: G1, quiet 3-run benchmark at d72a2e7 with median and p95; 60 fps met |
| `c02cec4` | `7a427bc` | AR6: release APK on the A54: town 59.7-59.8 fps and 10,000 objects 43.3-44.3 fps on Vulkan |
| `867ab1f` | `a9379a0` | Merge ar6-record: AR6 measurements and visual checks on the release APK (Vulkan and GLES3) |
| `7a1cc7c` | `5e1b1a7` | AR6: closed as is with the host's approval (release APK at the approximate vantage, dev bu |
| `b0be1ed` | `fbf51ae` | Merge ar6-close: AR6 closed as is (host-approved); AR8 evidence step ticked |
| `b7d5283` | `5e63c8e` | AR8: Android release 0.2.0 (32204eb, dd1f3c2a…b0e7) confirmed by the host; AR8 and both AI |
| `2eeb1f5` | `1284fe4` | Merge ar8-confirm: Android release 0.2.0 confirmed; AR8 done |
| `a7342c0` | `7a64fd2` | Settings hides the ambient-occlusion setting where the pipeline has no SSAO (Android's Mob |
| `f631856` | `b0a5672` | Merge ssao-setting: hide the SSAO setting where the pipeline has none (AR6 finding) |
| `e0b9f7f` | `bc31a00` | Mesh field test waits for each echo to reach the world, not just the field, so an undo nev |
| `d6cf050` | `dfd2330` | Merge mesh-test-race: fix the flaky mesh field undo test (it raced the echo) |
| `f1a77fd` | `3a73f24` | An update sent before the last one's echo also carries what differs from that one, so a qu |
| `75818c0` | `b173dc2` | Merge undo-echo-race: an undo before the echo keeps its fields |
| `1c03601` | `9f5b620` | A finger that lands and moves (or lifts) within one input update is never seen Began: the  |
| `884a9cd` | `ba25170` | Merge touch-began-race: one-finger drags no longer ignored when the landing and first move |
| `50dc589` | `1a23d2b` | Fly, Up and Down sit two buttons tall, clear of the view cube on a short phone; no button  |
| `9b00f59` | `1447548` | Merge fly-cluster-layout: the flying buttons no longer cover the view cube (AR8 finding) |
| `44ae62b` | `d065fd3` | tv-cli shows a position's third decimal when it is not zero, so a placed box reads 0.501 a |
| `769f7e4` | `44f6626` | Merge cli-third-decimal: tv-cli shows millimetres; the 0.501 finding was tv-cli rounding |
| `2ffd4ff` | `f5895b4` | Opening the file picker clears the last upload's message, and a rejoin starts the upload f |
| `bb9b0e5` | `2a483d5` | Merge upload-status-clear: opening the picker clears the last upload's message; a rejoin s |
| `00e7a65` | `c860ce1` | AR8 findings rechecked on the A54 (debug APK of bb9b0e5): joystick drags, fly buttons, upl |
| `4d245c9` | `75c3f02` | Merge a54-recheck: AR8 findings rechecked on the A54 (joystick drags, fly buttons, upload  |
| `2a2cb20` | `2b982b8` | package-android.sh names the APK by its certificate (-debug, -development, or the release  |
| `660e534` | `805adea` | Merge apk-names: package-android.sh names the APK by its certificate and never lets a debu |
| `3bce5e6` | `c296792` | AR8 look drags and the upload rejoin case rechecked on an Android 15 emulator: both pass |
| `88d83ec` | `ca92bf0` | Merge emu-recheck: AR8 look drags and the upload rejoin case pass on an Android 15 emulato |
| `7ad8fc0` | `cebd404` | AR8: the Linux package rebuilt from 88d83ec and checked: hosted player, server, tv-cli smo |
| `e84b861` | `fd479ac` | Merge tarball-checks: the Linux package rebuilt from 88d83ec and checked end to end |
| `9ad57e8` | `7ccb69c` | M2 done: the 88d83ec Linux package on a fresh Debian host (testbox) with a separate client |
| `08068a3` | `a99ae0a` | Merge m2-two-machines: M2 done with the 88d83ec package on testbox and a separate client |
| `cc5884c` | `e0d8899` | Android review follow-up: two sentences that still called finished work open (AR9's approa |
| `783abbe` | `a20fbae` | Merge ar-followup-tidy: two stale 'open' sentences in the Android review follow-up reworde |
| `eee3f89` | `67f9621` | AR6: the hidden ambient-occlusion setting seen on the A54 (debug APK of 783abbe) |
| `a2b1bed` | `e6c210c` | Merge ssao-on-phone: the hidden ambient-occlusion setting seen on the A54 |
| `3625817` | `8788ad0` | TODO catch-up: Android A0 and A4-A7 ticked from the D2/D3/AR6/AR8 phone records; TODO.md s |
| `e2373d2` | `57a8c23` | Merge todo-catch-up: Android TODO ticked from the phone records; TODO.md status and M4.I b |
| `1cc9d09` | `e390545` | package-android: per-invocation staging directory, optional log summary, failure hints; ad |
| `81e48d6` | `aa16716` | Merge af1-af3-packager into af-fixes |
| `44f4386` | `5b988db` | AF2: a ban discards the remembered worn items of a user who is away |
| `cbf4790` | `06bd2d9` | Merge af2-ban-worn into af-fixes |
| `4cf6654` | `ec6c095` | AF4, AF6: settle each update reply against its own request; keep timed-out upload claims u |
| `139ef58` | `bf3b953` | Merge af4-af6-replies into af-fixes |
| `74305af` | `dd926a7` | AF5, AF7: a late agent leave announces its join; overlapping fingers in one input update a |
| `0456cbc` | `eab965d` | Merge af5-af7-notices-taps into af-fixes |
| `e7c99f0` | `c11ee9b` | Android release fixes: spec and TODO added; AF1-AF6 ticked with their records, AF7 code do |
| `e910482` | `91e4d75` | Merge af-fixes: Android release fixes AF1-AF7 (packager staging and diagnostics, ban clear |
| `bddcad9` | `9eefd91` | unity.sh: compile and the test commands force the Linux target, so tests after an Android  |
| `b3fe20a` | `79a6bc9` | Merge unity-linux-target: unity.sh forces the Linux target for compile and tests |
| `89fb0aa` | `d89f735` | Android release audit fixes: spec and TODO for the December 14 audit of b3fe20a (A1-A7, AF |
| `3f2f921` | `6d283f5` | package-android: report and publish from the invocation's own verified bytes under a dist/ |
| `80d76e2` | `8dec3f1` | test-package-android: compare publish times with awk instead of bc |
| `8ec850b` | `5f4e625` | Merge a3-a4-packager into audit-fixes |
| `63077af` | `55d616c` | A2/A6: a ban clears only the remembered worn items, for in-world and CLI bans |
| `2f0a019` | `79a0a3b` | tv-store migration tests: check user rows survive with V14's last_banned_ms appended, inst |
| `14d3ae1` | `fe91d8a` | Merge a2-a6-ban-memory into audit-fixes |
| `a00ceed` | `eda52fa` | Android release audit fixes: spec and TODO for the December 14 audit of b3fe20a (A1-A7, AF |
| `f7d60fc` | `b27a1b7` | A1, A5: a refused Undo survives a Redo-clearing edit; request state is bounded at admissio |
| `b6f6893` | `0fc5785` | Merge a1-a5-requests into audit-fixes |
| `9fedd00` | `db54d24` | A7: tap decision honours the contact's greatest excursion, recorded from every touchscreen |
| `76572aa` | `7ca3fb0` | Merge a7-tap-excursion into audit-fixes |
| `46b42a2` | `e33dab1` | Audit fixes TODO: A1-A7 ticked with their records and the integrated gate on audit-fixes;  |
| `4bf2a7c` | `8b121fd` | Merge audit-fixes: Android release audit fixes A1-A7 (refused Undo across a new edit, CLI  |
| `6e9a1d2` | `a3d81fa` | AF8: automated gate and Linux package on 4bf2a7c recorded (check.sh, Android wrapper tests |
| `0c68158` | `309f596` | Merge af8-gate: AF8 automated gate and Linux package on 4bf2a7c recorded |
| `8dd73d1` | `fdc5f15` | AF7-AF10: A54 results for the signed candidate of December 14 recorded; new release key in |
| `035c279` | `281dca8` | Merge af8-device-results: A54 results for the December 14 signed candidate and the new rel |
| `6248bab` | `085a444` | Chat box on phones: collapsed box shows the whole newest message, button keeps clear of te |
| `952d567` | `b02c8ea` | Merge chat-box-fixes: phone chat box shows the whole newest message, keeps clear of its bu |
| `993d3e2` | `b7a9783` | C1: phone chat-box fixes recorded with the gate on 952d567; signed APK and A54 recheck to  |
| `2a1c661` | `758386e` | Merge chat-candidate-gate: C1 chat-box fixes and their gate recorded |
| `ace5930` | `e28a788` | C1: A54 results for the 2a1c661 signed candidate recorded; C1 done |
| `2029655` | `b2e4247` | Merge c1-device-results: A54 results for the 2a1c661 signed candidate; C1 done |
| `97c6960` | `43f87a8` | tv-cli: asset put/get names no longer set the display name |
| `a63e837` | `01e7ecd` | Merge tvcli-asset-name: asset put/get names no longer set tv-cli's display name |
| `dc7ac35` | `3edd2ca` | Tick B3's and L1's leftover sub-items: closed as not needed, no snapshot change for now |
| `401683b` | `feec892` | Tick R7.3: its fresh-machine check is M2's testbox run of December 13 |
| `eb04c4e` | `6304eea` | Plan: internet hosting from home by invite, the Android client's Wi-Fi default, and an And |
| `f4b0e91` | `5bec39f` | Merge plan-internet-android-server: plans for internet hosting by invite, the Android Wi-F |
| `b33aacf` | `ce6e8b2` | IN1: sessions know their peer address and whether it is local or remote |
| `26551e1` | `bb4613a` | Merge in1-peer-addresses: sessions know their peer address and whether it is local or remo |
| `a07ac0b` | `3d840b7` | tv-store: invites (schema version 15) |
| `a34010d` | `11d17a2` | Merge in3-invite-store: invites in the store, schema version 15 (IN3) |
| `a717025` | `a6b8567` | Limits for strangers: failed-login lockout, connection caps, /info (IN2) |
| `7c185a7` | `583001b` | Merge in2-limits: failed-login lockout, connection caps and local-only /info (IN2) |
| `49f295e` | `60d8147` | Invites and internet mode in the server (IN4) |
| `79094ae` | `45fb978` | Merge in4-invites: redeeming invites, invite commands and internet mode (IN4) |
| `0c242a6` | `1e503ad` | tv-cli: join by invite link, and a smoke check for invites |
| `1fa73d4` | `95f4dc2` | Merge in5-tvcli-invites: tv-cli joins by invite link, smoke invite check (IN5) |
| `8d68378` | `88f6732` | Client: invite links and the Host screen's internet mode (IN6) |
| `1bbbf71` | `36d7317` | Merge in6-client-invites: invite links in the client and invites on the Host screen (IN6) |
| `c1f17ed` | `b443c68` | IN7: the guide to hosting on the internet from home, linked from the README |
| `bb07b42` | `e2f69d7` | Merge in7-hosting-guide: the guide to hosting on the internet (IN7, not ticked) |
| `588ae30` | `66788d8` | IN8: security review of the network-facing code for internet hosting |
| `19a8db7` | `76ec833` | Merge in8-review: security review of the network-facing code (IN8 findings) |
| `1af7322` | `fee6769` | Hosting guide: forward straight to the server, no proxy or tunnel (review S5) |
| `a498f46` | `caade98` | Server: IPv6 /64 limits, lockout eviction, pre-upgrade timeout and caps, per-address pendi |
| `58ca286` | `73204e7` | Merge in8-fixes-conn: S1, S2, S3, S6 |
| `bcb39c7` | `b110bba` | Fix IN8 findings S4, S7, S10, S11, S12: live CLI moderation, small Hello and escaped logs, |
| `fbf6853` | `6d0e895` | Merge in8-fixes-session: S4, S7, S10, S11, S12 |
| `4daf288` | `e32752e` | IN8 fixes: the CLI revoke test starts its plain internet-mode world with allow_plain_inter |
| `615ba9e` | `78e1562` | IN8 fixes: connection addresses debug-print only the address, not the guard and its lockou |
| `cb24561` | `d62c547` | IN8 done: record the decisions on each finding and tick it |
| `3429e05`, `378f396` | `8496556` | Android Wi-Fi: WF0 skipped (no Wi-Fi without internet to test on); loopback worlds clear t |
| `56583f8`, `33bbf34` | `5c0bdd4` | Android: Wi-Fi by default, with an Allow mobile data setting (WF1) |
| `8de6b3b`, `bd073a2` | `ef335ae` | WF1: fail safe - a failed Wi-Fi binding or library refuses the connection instead of letti |
| `2dd7be5`, `cfedd49` | `c631a1c` | WF1: record the fail-safe rerun; the release build is still the host's |
| `4b4c58b`, `2399430` | `17479b1` | Merge wf1-wifi-binding: Wi-Fi by default, Allow mobile data, fail safe (WF1) |
| `58322b9`, `de7828a` | `a24411e` | AS0 done: the server builds for Android unchanged and runs on the A54 |
| `9260ad5`, `025e05a` | `dc4235d` | tv-server: several listeners, local-only option, host-side admin calls (AS1) |
| `0342827`, `75a6d61` | `20b4744` | AS1: the host-side admin refuses to demote or ban the world's last owner |
| `e7a69f0`, `dd48f7e` | `0aef07c` | Merge as1-listeners: several listeners, local-only option, host-side admin with a last-own |
| `c4cefec`, `1e90462` | `6aedb67` | AS2: tv-server-android, a plain Rust host API and a JNI layer for the Android server app |
| `563e70a`, `f29a42d` | `55dc674` | Merge as2-android-lib: the native library for the phone server app (AS2) |
| `b866547`, `2c3d4c1` | `bc7b615` | AS3: minimal Tinyverse Server app, foreground service and packaging script |
| `e2bea6f`, `9966f4d` | `3dfd5ab` | Merge as3-server-app: the minimal Tinyverse Server app and its packaging script (AS3, phon |
| `6d1d6ad`, `91fa9b4` | `2691068` | AS5: Tinyverse Server screens (worlds, world, people, password, log, settings), zip export |
| `7c22946`, `f2c6f92` | `bce0c3e` | Merge as5-server-screens: worlds, people, password, log, settings, export and import (AS5, |
| `08903d6`, `98f4e2c` | `f110e34` | README: invite links, Wi-Fi only with Allow mobile data, and the coming server app |
| `4568277`, `4c45875` | `f5d2466` | Android server AS4: network rule (Wi-Fi, hotspot, never mobile data), following changes |
| `cb5c3e2`, `6b92133` | `a222864` | Merge as4-server-networks: Wi-Fi and hotspot listeners, never mobile data (AS4, phone chec |
| `9ec87a2`, `427f777` | `9c7ad47` | Dependencies: serde_json 1.0.157 for RUSTSEC-2026-0649/0650/0659, and replace yanked serde |
| `763221e`, `ad01a54` | `ecae586` | Merge deps-audit: serde_json security update, yanked crates replaced |
| `60683cb`, `baab4ef` | `e90cb18` | IN8 deferred: script tick budget, outbound byte cap, reissue ends old-token sessions, name |
| `94fd4ce`, `2ca8f2a` | `b2babe2` | Merge in8-deferred: script budget per tick, outbound byte cap, reissue ends old sessions,  |
| `37a3730`, `ee08fc1` | `5fb6f83` | IN7: the guide's screenshots are taken during IN9 |
| `ddabe4c`, `0783977` | `192d2a5` | Fix review P1-P4, P6, P7: charge numeric-string counts, pattern class length and gsub repl |
| `185dcf7`, `46faf5a` | `76f9004` | Merge review-p-fixes: script charges for numeric strings, long patterns and replacements;  |
| `93b8125`, `a6267ba` | `a64c4ae` | IN9 done from outside on mobile data; the guide's Host screen screenshots (IN7) |
| `b195999`, `1aa63a1` | `9215963` | Host screen: three-way stop-hosting question, disabled toggle tick, log keeps following |
| `744e04f`, `51b297e` | `aa8ca9f` | Tests: answer the three-way stop-hosting question, use distinct user names |
| `3ce5c69`, `1dba09d` | `1329bb5` | Merge host-screen-fixes: three-way stop-hosting question, disabled toggle tick, log keeps  |
| `56e0348`, `94e3d16` | `8b45e11` | Phone checks: WF2 cases, AS3 done, AS4 and AS6 partly, on the A54 |
| `55276cc`, `642693a` | `46013df` | IN9 notes: the disabled-toggle tick is still missing on screen |
| `8372192`, `72c759c` | `b465fbc` | UI: draw our own checkmark image on checked toggles, so a disabled toggle shows its tick |
| `0c53b41`, `12a7464` | `23cc1fc` | Merge toggle-tick: our own tick image, so disabled checked toggles show their tick |
| `9f98d31`, `39ba6c1` | `0160375` | Server app: readable template picker, dark status bar icons on the light theme |
| `147997b`, `8fba2d2` | `877fae9` | Merge server-app-ui: readable template picker, dark status bar icons in the server app |
| `1898a39`, `f6bc10a` | `7fdd3b9` | AS3: the server app's picker and status bar fixes checked on the A54 |
| `f007c56`, `62ee4d4` | `1ca5f63` | AS4 done: the A54's hotspot is swlan0; AS6 hotspot checks without a second device |
| `79c4fb6`, `b2d4ebe` | `8f1a3f9` | Server app: dark theme by default with a Light theme switch; hotspot interfaces labelled H |
| `2d084ca`, `ff09441` | `e5c19f5` | Merge server-app-dark: the server app is dark by default with a Light theme switch; hotspo |
| `d66c2c8`, `810069d` | `1692e73` | AS6: thirty minutes with three players and scripts, and ten minutes screen off, unplugged  |
| `71e492f`, `0bfc132` | `338ba1b` | Docs: drop the phone's carrier address and the home Wi-Fi name |
| `5745285` | `1765f34` | Docs: table of commit ids changed by the December 15 history rewrite |
