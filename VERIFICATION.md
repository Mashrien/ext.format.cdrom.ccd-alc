# Focused verification

- Linux x64 NativeAOT publish produced
  `../MNX_Builds/ext.format.cdrom.ccd-alc/linux-x64/ext.format.cdrom.ccd-alc.mnxp`
  (3,163,528 bytes).
- Native descriptor: plugin 1.1.0, hosts 3.1.0–3.1.999.65535; ABI 1.
- `python3 tests/smoke.py` completed successfully after the final implementation:
  **29 ABI checks** in one overall headless smoke.
- Covered real CCD/IMG/SUB, MDS/MDF, NER5 and older NERO container creation/read
  and edits; filesystem create/list/add/replace/delete/extract; buffered and
  forward/backward stream previews; preserved SUB prefix and MDS header;
  cancellation/original preservation; malformed footer and multisession rejection.
- Independent `xorriso` extraction of the decoded filesystem payload matched
  the expected member contents after mutation.
- Temporary fixtures were isolated; no desktop window or installed host was used.
- DAO and uncommon external proprietary profiles were inspected statically but
  are not independently corpus-validated. Windows build/runtime remains unverified.
- No external codec library, executable or package is used by the provider.
