# Changelog

Notable changes to HardwareIds.NET and HardwareIds.Cpp. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and the versions [Semantic Versioning](https://semver.org): a new serialized property is a minor version, a renamed or
removed one a major version. The `Publish` workflow packs the section of the released version as the release notes.

## [2.8.0] - 2026-12-21

### Added

- `driver_version`, `driver_date` and `driver_file` in `network_adapters` (.NET and C++): the version, the date and the
  file name (such as `e1r.sys`) of the adapter's driver. The date is the calendar date of the driver, the same in every
  time zone. They change when the driver is updated.

### Changed

- The JSON schema requires `driver_version`, `driver_date` and `driver_file` in `network_adapters`: a snapshot from 2.7.0
  validates against the schema of 2.7.0, not this one.

### Fixed

- `driver_date` in `video_controllers` (.NET and C++) is the calendar date of the driver, without a UTC offset
  (`2022-07-19T00:00:00`). It was converted to local time, so the same driver had a different date in each time zone, a day
  early in the Americas.
- HardwareIds.Cpp: the `subject` of a TPM certificate whose subject is empty, as in EK certificates, is the directory name
  of its subject alternative name (the TPM's version, model and manufacturer), like in .NET, instead of an empty string.

## [2.7.0] - 2026-12-18

### Added

- The TPM's `certificates` include the certificates in its EK certificate indices of the TCG EK Credential Profile (.NET
  and C++), read with `TPM2_NV_Read` through TBS: the RSA, ECC and high-range EK certificates (`0x01C00002`, `0x01C0000A`,
  `0x01C00012` to `0x01C0001E`) and the EK certificate chain from `0x01C00100` on. Firmware TPMs such as Intel PTT keep
  there the CA certificates that issued the EK certificate (for Intel, the CSME ROM, kernel and PTT CAs of the On-Die CA),
  which the PCP stores read so far do not return. Their `source` is the index, such as `NV/0x01C00100`. An index is read
  only when its own empty authorization opens it and dictionary-attack protection ignores it. `ScanTpmKeys = false` leaves
  them out too.

## [2.6.0] - 2026-12-16

### Added

- `serial_number` and `uuid` in `video_controllers` (.NET and C++): the board serial number and the UUID of NVIDIA GPUs,
  from NVML (`nvml.dll`) and, for the serial number when NVML has none, NVAPI (`nvapi64.dll`). Both libraries come with
  the NVIDIA driver; they are loaded from the system directory only, and only when an NVIDIA adapter is present. Both
  properties are `null` for other GPUs, and the serial number for boards that store none, as most GeForce boards do.

### Changed

- The JSON schema requires `serial_number` and `uuid` in `video_controllers`: a snapshot from 2.5.0 validates against the
  schema of 2.5.0, not this one.

### Security

- The .NET Framework 4.8 target depends on `System.Text.Json` 10.0.16 instead of 10.0.12, which has two high severity
  vulnerabilities ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg),
  [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89)). The .NET 10 target uses the one of the runtime.

## [2.5.0] - 2026-11-09

### Added

- `ScanTpmKeys` and `ScanTpm` in `HardwareIdsConfig` (.NET and C++), both enabled by default. The TPM's public keys and
  certificates take most of the time of a scan, a few hundred milliseconds against about 10 ms for everything else:
  `ScanTpmKeys = false` leaves them out and keeps what TBS and the TPM capabilities report, `ScanTpm = false` leaves the
  whole TPM out. In C, `HardwareIds_GetSnapshotJsonEx` takes the `HARDWAREIDS_SKIP_TPM_KEYS` and `HARDWAREIDS_SKIP_TPM`
  flags; `HardwareIdsSnapshot` takes `--no-tpm-keys` and `--no-tpm`.

### Changed

- `GetHwidAsync` runs the collectors on the thread pool: awaiting it no longer blocks the calling thread while the
  hardware and the TPM are read. `GetHwid` still runs them on the caller's thread.
- The README packed for NuGet.org starts with a Markdown title in place of the HTML header, which NuGet.org printed
  as text, and its relative links point to the files of the release on GitHub.
- Every build compares the public API of the package with the previous release, and fails on a removed or changed member.

### Fixed

- The `$id` of `hwid.schema.json` names the release (`.../v2.5.0/hwid.schema.json`) instead of the `master` branch. A
  validator that caches schemas by identifier, opis/json-schema for one, resolved the references of a second version
  against the first one it had loaded; the schemas of 2.3.0 and 2.4.0 share an identifier but also the same definitions.
- `Hwid.LibraryVersion` is `null` after deserializing a snapshot that has no `library_version` (any version before
  2.4.0), instead of the version of the library that deserialized it. The property is a nullable string accordingly.

## [2.4.0] - 2026-11-03

### Added

- `library_version`, the last property of every snapshot: the version of the library that produced it, which names the
  JSON schema describing it. `HardwareIds.Version` (.NET) and `HardwareIds::Version()` (C++) expose the same value.
- `Hwid.ToJson()` and the source-generated `HwidJsonContext`: the JSON of `JsonSerializer.Serialize(Hwid)` without
  reflection, for trimmed and Native AOT applications. The library is marked AOT-compatible, and CI compares the snapshot
  of a Native AOT build with the one of the JIT build.

### Changed

- The JSON schema requires `library_version`: a snapshot from 2.3.0 validates against the schema of 2.3.0, not this one.
- The version has a single source, the `VERSION` file at the root of the repository, read by the .NET and C++ builds
  alike; the Publish workflow refuses a tag that does not match it, or that has no dated section in this file.

## [2.3.0] - 2026-11-01

### Added

- TPM capabilities, public keys (endorsement, storage root and persisted keys) and certificates, with the failures of
  the restricted queries listed in `tpms[].errors`.
- `hwid.schema.json`, a strict JSON Schema (draft-07) of the snapshots, attached to each release.

## [2.2.0] - 2026-10-06

### Added

- HardwareIds.Cpp, a C++20 port with a C API that writes the same JSON byte for byte; CI compares the snapshots of both
  libraries on every push.

## [2.1.1] - 2026-09-23

### Fixed

- Physical network adapters require a connector-present interface, as WMI does.

## [2.1.0] - 2026-09-23

### Added

- Richer identifiers: per-disk NVMe, ATA, SCSI VPD and DUID fields, firmware, WWN and partition table GUID; PnP instance
  paths; monitor EDID hash and manufacture date; chassis; Bluetooth radios; batteries; machine GUID, hardware profile
  GUID, install time and machine SID.
- CI and Publish workflows; NuGet.org is reached through Trusted Publishing.

### Fixed

- Processor IDs, physical adapter detection and EDID serials match WMI, the processor name keeps its padding, and
  network adapters that are no longer present are skipped.

## [2.0.0] - 2026-09-16

### Changed

- Hardware information is read directly from the Windows APIs (SMBIOS, storage and NDIS IOCTLs, PnP, EDID, registry,
  spooler, WlanAPI) instead of WMI and wrapper libraries: a scan takes about 10 ms instead of seconds, and the library
  has no third-party dependencies anymore. The public API is unchanged; the targets are .NET 10 and .NET Framework 4.8.
