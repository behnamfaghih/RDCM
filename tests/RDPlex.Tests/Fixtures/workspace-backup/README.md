Workspace backups written by published versions of RDPlex, from fictional data. Each file was made by that version's own `RDPlex.dll`, taken from its release ZIP after the checksum matched:

```powershell
RDPlex.Tests.exe --backups-with-older-version <RDPlex.dll of the older version> <folder>
```

Every ordinary run of the checks verifies and recovers them ("workspace backup I8").
