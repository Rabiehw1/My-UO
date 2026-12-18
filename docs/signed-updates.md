# Signed client updates

## Provisioning before the first production run

1. Restrict the GitHub environment `production` to protected `main`, with required reviewers. Protect workflow, signing script and updater changes in branch review.
2. Generate a dedicated RSA key on an administrator-controlled system. Keep the PEM outside source control and back it up offline. These commands print only the public key.

   ```sh
   umask 077
   openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out update-private.pem
   openssl pkey -in update-private.pem -pubout -outform DER | openssl base64 -A
   ```

3. Put the single-line base64 SPKI in the repository Actions variable `MYUO_UPDATE_PUBLIC_SPKI`. Put the entire private PEM in the **production environment secret** `UPDATE_SIGNING_PEM`. Never give the build job the PEM. Check the protected key fingerprint through an independent channel before approval.
4. The release build embeds the public value as assembly metadata. Local builds without a key or release marker still launch and cannot install untrusted packages. To test locally, use a separate disposable key and set the public environment variable before building. In a scratch directory containing a test ZIP and its root `v.txt`, set `PACKAGE_NAME=LordBritishKW-win-x64`, `VERSION` matching the marker, `EXPECTED_SHA256` to the tested ZIP's hex SHA-256, and provide the disposable signing PEM and public variable to `bash /path/to/tools/sign-release.sh`. Run the .NET unit tests with `dotnet test tests/ClassicUO.UnitTests -c Release`. Do not dispatch a release for verification.

The normal build, version lookup and Windows release build have read-only repository permissions. The Windows job tests the source SHA, packages the same client DLL, and passes the immutable artifact ID and ZIP hash to the publisher. Only the approved publisher signs, tags and publishes. It checks the main head again before publishing. The client verifies RSA PKCS#1 v1.5 SHA-256 over the exact bytes of manifest.txt, then compares the version, platform, asset name, byte count and digest. The ZIP limit is 1 GiB, expansion limit 4 GiB and entry limit 50,000.

## Rollout and rollback

Legacy clients cannot authenticate their first upgrade. Distribute the first trusted build and its digest through a separately authenticated channel. For planned rotation, first distribute an old-key-signed bridge build containing the new public key while retaining the old signing secret. Use a separately verified installation for clients that miss the bridge. Change the publisher's key comparison for that bridge under review, because the normal workflow rejects a key mismatch. For compromise, suspend publication and bootstrap again through an independent trusted channel.

The installation mutex covers synchronous replacement and startup recovery. A pending journal requests rollback to the saved version. A clean second start does nothing. If startup reports an incomplete recovery, close all clients and preserve the entire installation including hidden files before restoring from backup. A Windows binary locked against replacement may need a rename followed by a move. If interrupted in that gap or before managed startup can run, restore the missing launcher or runtime from `.update-recovery/files` first, then launch to finish recovery. The previous generated restore scripts had no callers in the tree. Do not run them concurrently with an installer.

To roll back a release, package reviewed working code with a newer version and sign it. Never downgrade the verifier or reuse a version. For source rollback, revert the relevant commits in reverse order with publication paused. Restore the localization commit independently as needed. No player profile migration is required.

## Review checks against 30.0.0 source at 0f750b2

| Finding | Observed behavior and correction | Linux checks |
| --- | --- | --- |
| #3 | Timed requests kept stale fields and scripts could wait forever. Owned requests now expire on access, use generation IDs, and clear on shutdown. Unowned player targeting can wait indefinitely. | HealingCursorTests, including clock advancement and replacement |
| #12 | Startup could skip locking before the marker existed. Startup now waits at most five seconds and refuses partial recovery. | UpdateInstallerTests, including competing threads and repeated recovery |
| #13 | Numeric overflow or a skipped skill could corrupt subsequent caps. Merge whole points by normalized skill name and preserve previous valid rows. | ShardSkillCapsTests |
| #14 and #15 | The client trusted release metadata without a digest, and build jobs inherited write access. See the signed workflow above. | ManifestTests, disposable OpenSSL key, modified digest rejection and actionlint |
| #16 | Of 187 initial candidates, retain 23 computed or optional keys. The single embedded English fallback loses 164 unused keys. | python3 tools/check_language_keys.py --fail reported 3,667 entries including 273 dynamic and zero stale |

The Linux .NET 10 Release suite passed all 2,320 tests including 29 targeted cases. The build regenerated a date in the scripting documentation, which was excluded. Windows and macOS, two live clients under interruption, real shard agent behavior, visual checks in English and a translated locale, and production GitHub Actions still need verification. No release was published.
