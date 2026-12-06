# Shared hostile GLB corpus

Small hostile and boundary model files, and `manifest.json`, which gives each
file's expected result: `admit` or `refuse`. An entry may carry a `reason`, a
phrase (case-insensitive) that both validators' refusal messages must contain.
Gallery entries point at `tools/gallery/meshes/` by relative path.

Two suites run every entry and check the manifest, so the server (`glb.rs`,
`assets.rs`) and the client (`GlbLoader`) must give the same answer:

- Rust: `glb::tests::the_hostile_corpus_gives_the_manifest_results`
  (`cargo test -p tv-server --lib corpus`).
- Unity EditMode: `GlbCorpusTests.EveryCorpusFileGivesTheManifestResult`, which
  finds this folder by walking up from the Unity project to the repository root.

## Regenerating

The `.glb` files and `manifest.json` are written by `gen.py` (Python 3 standard
library only):

    cd server/crates/tv-server/tests/fixtures/glb && python3 -I gen.py

Each file is the one-triangle model with a single mutation; the script says
what each one is in the manifest's `note`. To add a case, add it to `gen.py`,
regenerate and commit the script, the new file and the manifest together.
Never hand-edit a `.glb`.
