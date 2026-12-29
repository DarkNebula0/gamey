# Making a version for everybody

macOS only opens a downloaded app without a warning when it is signed with a **Developer ID** certificate and Apple has
checked ("notarized") it. `scripts/package-mac.sh` does both. It is not the App Store: Apple only scans the app for malware.

## Once per Mac

1. **Certificate:** Xcode › Settings › Apple Accounts › your team › Manage Certificates › **+** › *Developer ID Application*.
   It needs the paid Apple Developer Program, and only the account holder can make it. An "Apple Development" certificate is not enough. Keep a
   backup (Keychain Access › export as .p12): Apple only allows a few of them.
2. **Notary login:** make an app-specific password at account.apple.com › Sign-In and Security, then run this and answer
   its questions (Apple Account, that password, team ID from developer.apple.com/account). It is kept in the keychain, never in this repository:

   ```sh
   xcrun notarytool store-credentials gamey-notary
   ```

3. Check: `scripts/package-mac.sh --check`

## Every version

1. The recipes this version needs are on `main` of the recipe repository. The app brings none: it fetches them at its first start.
   An older app reports recipes with a newer `protocol` instead of using them wrongly.
2. Build, sign, let Apple check it (this uploads the app to Apple) and test the finished zip as if it was downloaded:

   ```sh
   scripts/package-mac.sh 1.0.0 --notarize
   ```

3. Share `dist/Gamey-1.0.0.zip`, for example as a GitHub release. Don't change the app or zip it again with something else than `ditto`.

If Apple refuses, the script prints the reasons per file.

The script builds with Microsoft's .NET (it fetches a pinned one into `dist/cache`), not with an installed one: Homebrew's needs
libraries of Homebrew's. It stops when a part of the app needs something only this Mac has, or when it doesn't know the license of a
package (`scripts/collect-licenses.py`).

## How it is signed

Every program and library on its own, from the inside out, with the hardened runtime. The entitlements are `allow-jit`
(.NET) and `audio-input` (macOS asks the app a game was started from for the microphone). Without a Developer ID certificate
the script signs for this Mac only.

To try the app like on a new Mac, without touching your own settings:

```sh
GAMEY_SETTINGS_DIR=/tmp/gamey-new dist/Gamey.app/Contents/MacOS/Gamey.App
```
