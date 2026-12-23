# Release signing: keys, procedure and rotation

This is the maintainer's procedure for producing a release that SAV's updater
will accept. The design and its threat model are in
`UPDATE_SECURITY_DESIGN.md`. The tool is `tools/SAV.ReleaseSigner`, which
builds to `sav-release-signer.exe`. It reuses SAV's own signature and manifest
code, so anything it writes has already passed the parser SAV runs.

> **Keys in use (since 2026-12-20).** Key 1, `08ea01b6ca098fca6ed502b754d901ba`,
> signs releases; it is passphrase-encrypted on the maintainer's machine.
> Key 2, `32c4c41d592db29d2e4eba8610a86bbf`, is the backup, meant to be kept only
> offline.
> Both are pinned in `src/SAV.Updates/ShippedTrust.cs`.

## Before the first key: decisions for the user

1. **Where the key file lives.** It must be outside every repository; the tool
   refuses a path inside a git working tree. Pick a folder on an encrypted
   volume (BitLocker) under the user's profile, never a synced folder
   (OneDrive, Dropbox), and never a shared drive.
2. **The passphrase.** At least 12 characters; a long random one kept in a
   password manager. The key file is useless without it, and **a lost
   passphrase cannot be recovered**.
3. **Backup.** Keep two offline copies of the encrypted key file, for
   example two USB drives stored in different places. The passphrase goes in
   the password manager, **not** alongside the file.
4. **A second, offline backup key** (recommended). Generate a second key the
   same way and store it only offline. Pin **both** in SAV. If the everyday key
   is lost or leaked, the backup key can sign the release that removes it.
   Without a second pin, losing the only key means users must update by hand
   once.

## One-time setup (after approval)

```powershell
& "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe" build tools\SAV.ReleaseSigner -c Release
$signer = "tools\SAV.ReleaseSigner\bin\Release\net10.0-windows\sav-release-signer.exe"

# Prompts for the passphrase twice; writes an AES-256 / PBKDF2-SHA256
# (600,000 iterations) encrypted PKCS#8 file. Prints the key id and the
# PUBLIC key only.
& $signer keygen --out "<approved folder>\sav-release-key-1.p8"
& $signer keygen --out "<offline media>\sav-release-key-2-backup.p8"
```

Then pin the printed public keys and the approved repository in
`src/SAV.Updates/ShippedTrust.cs`:

```csharp
public static UpdateTrust Current { get; } = new()
{
    Owner = "<approved owner>",
    Repository = "<approved repository>",
    Keys =
    [
        new PinnedKey("<key id 1>", Convert.FromBase64String("<public key 1>")),
        new PinnedKey("<key id 2>", Convert.FromBase64String("<public key 2>")),
    ],
};
```

Also update `The_shipped_configuration_is_exactly_what_the_user_approved` in the
same change. That test pins the exact repository and keys on purpose, so
neither can change without someone noticing.

The public key is not secret; it ships in every SAV executable. The private
key file and its passphrase must **never** be:

- committed, or copied into a repository folder;
- attached to a release or an issue;
- pasted into a chat, an AI tool or a CI secret;
- printed, logged or screenshotted.

The tool never prints the private key. It reads the passphrase from the
console only; there is no environment variable or file for it, so it cannot
end up in a CI secret or a shell history by design. The key file is created
readable by the current Windows user only. An unencrypted key is refused
unless it is a marked test key and the command passes `--allow-test-key`.

## Signing a release

1. Build and package as usual: `tools\package.ps1` produces the setup, the
   portable zip and `SHA256SUMS.txt` in `release\`. It stops if the runtime,
   the SQLite engine or any shipped package has a published advisory.
2. Write the release notes in English and Arabic (plain text).
3. Create the manifest from the files actually built:

   ```powershell
   & $signer manifest --version <version> --dir release --notes-en notes-en.txt --notes-ar notes-ar.txt
   ```

   This hashes each package and writes `release\sav-release.json`. Nothing is
   written unless SAV's own parser accepts the result.
4. Sign. This prompts for the passphrase, signs, verifies with the public half
   exactly as SAV will, then writes `release\sav-release.json.sig`:

   ```powershell
   & $signer sign --key "<approved folder>\sav-release-key-1.p8" --manifest release\sav-release.json
   ```
5. Verify independently, against the files that will be uploaded:

   ```powershell
   & $signer verify --manifest release\sav-release.json --sig release\sav-release.json.sig `
       --pubkey "<public key 1>" --dir release
   ```
6. Upload all seven files to the GitHub release `v<version>`, unchanged:
   - the setup;
   - the portable zip;
   - the source and documentation zips (`SHA256SUMS.txt` lists them too);
   - `SHA256SUMS.txt`;
   - `sav-release.json`;
   - `sav-release.json.sig`.

   Publish it as a normal release, not a draft or pre-release (SAV ignores
   both). The tag must be exactly `v<version>`, for example
   `v1.0.4`, on the commit the files were built from.

Do not edit any file after step 4. Changing the manifest, even one character
of the notes, breaks the signature. Changing a package breaks its hash.

## Rotation

To replace key 1 with key 3, in this order:

1. Generate key 3. Release N pins **1, 2 and 3** and is signed with key 1.
2. Release N+1 and later are signed with key 3.
3. Release N+2 drops the pin for key 1.

A release can never introduce its own signing key: SAV accepts a manifest
only under a key it already pins.

## If a key is lost or leaked

- **Lost (not leaked).** Sign the next release with the backup key, and pin a
  new backup key in it.
- **Leaked.** Act at once:
  1. Sign an emergency release with the backup key. It removes the leaked pin
     and adds a new backup key.
  2. Publish it.
  3. Tell users through the README and release notes.

  Anyone holding the leaked key can sign manifests that builds still pinning
  it will accept, so speed matters.
- **No second key pinned.** Users must download and install the next version
  by hand from the release page. That release pins a new key.

## Public verifier configuration

The values a third party needs to check a release by hand:

- **Algorithm:** ECDSA over P-256 with SHA-256, signature in IEEE P1363 form
  (r‖s, 64 bytes).
- **Signed bytes:** the ASCII string `SAV-RELEASE-MANIFEST/1` followed by a
  line feed (0x0A), then the raw bytes of `sav-release.json`.
- **Signature line:** `sav-sig/1 <keyId> ECDSA-P256-SHA256-P1363 <base64>`.
- **keyId:** the hex of the first 16 bytes of the SHA-256 of the
  SubjectPublicKeyInfo (DER).
- **Pinned public keys:** in `src/SAV.Updates/ShippedTrust.cs`. The README lists
  their key IDs only.

## The isolated end-to-end test key

`tools\E2E-Update.ps1` uses `keygen --insecure-test-key` to make a throwaway,
unencrypted key in a temporary folder. It then runs `test-trust` to compile
that key into a **test-identity** build (`-p:SavTestIdentity=true`), which has
its own:

- data folder;
- mutex;
- uninstall key;
- Start-menu entry;
- product name, `SAV UPDATE TEST BUILD - NOT FOR RELEASE`.

The packager refuses such a build, and the test key is deleted with its
folder. It is not the release key and never becomes one.
