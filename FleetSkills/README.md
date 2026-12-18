# FleetSkills

Extends commander skill tree bonuses to player fleet ships beyond the flagship (starting with the Mining skill tree).

- **Plugin GUID**: `com.marty.fleetskills`
- **Target Game**: Vanguard Galaxy (Unity 6000.4.7f1 Mono / `netstandard2.1`)
- **Framework**: BepInEx 5 (x64)

## Build

```bash
dotnet build -c Release -p:GameManagedDir="/path/to/Managed"
```

## Install

Copy `bin/Release/netstandard2.1/FleetSkills.dll` into:

```text
<Vanguard Galaxy>/BepInEx/plugins/FleetSkills/FleetSkills.dll
```
