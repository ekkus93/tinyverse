# Making the Android release keystore

For AR8 in [TODO_ANDROID_REVIEW_FOLLOWUP.md](TODO_ANDROID_REVIEW_FOLLOWUP.md)
and the signing rule in [SPEC_ANDROID.md](SPEC_ANDROID.md#11-packaging). The
host does this once, by hand. The keystore and its password never go in the
repo, in a log, or to an agent.

**Keep the keystore safe.** Every later version of the app must be signed
with the same key, or Android will not install it over the old one: a phone
would have to uninstall Tinyverse, and lose its saved worlds and settings,
first. Back up the file and its password together somewhere other than this
PC (a password manager holds both well).

## 1. Make the keystore

`keytool` comes with Unity's Android module; nothing needs installing.

```
mkdir -p ~/.config/tinyverse && chmod 700 ~/.config/tinyverse
JDK=~/Unity/Hub/Editor/6000.6.11f1/Editor/Data/PlaybackEngines/AndroidPlayer/OpenJDK
$JDK/bin/keytool -genkeypair -v \
  -keystore ~/.config/tinyverse/android-release.keystore \
  -alias tinyverse -keyalg RSA -keysize 4096 -validity 10000 \
  -dname "CN=Tinyverse"
chmod 600 ~/.config/tinyverse/android-release.keystore
```

`keytool` asks for a password twice. It makes a PKCS12 keystore, where the
key has the same password as the keystore. `-validity 10000` is about 27
years; Google Play asks for a key valid past 2033. The `CN` is only a label
on the certificate; put your own name or leave it as it is.

Check what you made:

```
$JDK/bin/keytool -list -v -keystore ~/.config/tinyverse/android-release.keystore | grep -E "Alias|SHA256:|Valid"
```

Note the SHA-256 fingerprint: AR8 checks the APK's certificate against it.

## 2. Build the release APK

The build reads the passwords from three environment variables. Set them in
the shell you build from, without leaving them in the shell's history, for
example:

```
read -rs -p "Keystore password: " TINYVERSE_ANDROID_KEYSTORE_PASS; echo
export TINYVERSE_ANDROID_KEYSTORE_PASS
export TINYVERSE_ANDROID_KEY_PASS="$TINYVERSE_ANDROID_KEYSTORE_PASS"
export TINYVERSE_ANDROID_KEY_ALIAS=tinyverse
scripts/package-android.sh
```

The build log says `[AndroidBuild] signing with the release keystore`, and
`dist/tinyverse-<version>-arm64.apk` is release-signed. If the keystore or
any variable is missing it says `signing with the debug key (…)` instead, and
the APK is written as `dist/tinyverse-<version>-arm64-debug.apk`, leaving any
release APK in place. The script names the APK by the certificate apksigner
finds in it, and refuses to keep one that was meant to be release-signed but
carries the debug key.
The build puts the path and passwords into Unity's project settings only for
the build and clears them afterwards, so `git status` stays clean.

Only one Unity editor can open a project at a time: build from a checkout no
other editor has open.

## 3. Check the APK's signature

```
SDK=~/Unity/Hub/Editor/6000.6.11f1/Editor/Data/PlaybackEngines/AndroidPlayer/SDK
$SDK/build-tools/36.0.0/apksigner verify --print-certs dist/tinyverse-*-arm64.apk | grep -E "DN|SHA-256"
```

The certificate's SHA-256 must be the one `keytool -list` showed (apksigner
prints it in lower case without colons), and the DN
must not be `CN=Android Debug`. Record that fingerprint, the APK's own
`sha256sum` and the revision for AR8. Then the agent can install and run the
APK; it needs neither the keystore nor the password for that.

## 4. Installing over a debug build

A phone that has a debug-signed Tinyverse (any build from before this one)
refuses the release APK with `INSTALL_FAILED_UPDATE_INCOMPATIBLE`, because
the keys differ. Uninstall the old build first (`adb uninstall
net.tinyverse.app`). That deletes its saved settings, recent worlds and
identity tokens; it joins worlds as a new user afterwards.

## Key history

| Made | Certificate SHA-256 | Signed | Status |
|---|---|---|---|
| December 13, 2026 | `7d0e7bfee0d1ed28ff97976da65d0df93113a58154bf60c2b1dc72e815b4ec9b` | The confirmed 0.2.0 APK (`dd1f3c2a…b0e7`, from `32204eb`) | Retired: its password was lost. The file is kept on the host as `~/.config/tinyverse/android-release-2026-12-13.keystore`. |
| December 14, 2026 | `a9f4145ab3de06375cad48f528c05df420f87df47d0313d6de5c67e8e626ff8a` | Release candidates from December 14, 2026 ([record](ANDROID_RELEASE_CANDIDATE_2026-12-14.md)) | Current. Valid until May 1, 2054. |

A phone with an APK signed by the retired key refuses an update signed by
the current one, as with a debug build (section 4): uninstall Tinyverse
first, which deletes its settings, recent worlds and identity tokens.
Tinyverse is not on the Play Store, so no store holds it to the old key.
