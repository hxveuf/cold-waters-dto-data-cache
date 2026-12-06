# Cold Waters DTO Data Cache

A BepInEx plugin for **Cold Waters** that cuts the main-menu reload from ~6.8s to ~0.58s (~12x) by snapshotting parsed game data into DTOs instead of re-parsing thousands of text lines on every scene reload.

面向《冰冷海域》(Cold Waters) 的 BepInEx 插件：把首次加载后解析好的数据表快照成纯 DTO 对象，回主菜单时直接恢复，跳过重复的文本解析，把重载时间从约 6.8 秒降到约 0.58 秒（约 12 倍）。

## Measured result / 实测效果

| Scenario | First load | Reload to main menu |
|---|---:|---:|
| Vanilla | ~6.8 s | ~6.8 s |
| DTO only | ~6.8 s | **0.58 s** |
| DTO + FastDataLoad | ~6.8 s | ~0.59 s |

FastDataLoad adds no extra benefit once DTO is enabled, because DTO already skips text parsing entirely.

## How it works / 工作原理

- On the first load, `Patch_LoadScreen.Postfix` wraps the load coroutine and snapshots the 9 data fields of `Database` (ships, weapons, depth charges, sonar, aircraft, countermeasures, subsystems, radar, aerial sonobuoy ID) into plain DTO containers via reflection.
- On subsequent reloads, `Patch_LoadScreen.Prefix` clears the load coroutine dictionary and injects a single `DTO Restore` coroutine that rebuilds the arrays from the snapshot.
- Two side effects that are set during parsing are also handled:
  - `countermeasureObject` / `depthChargeObject` scene instances (49 objects) are moved under a `DontDestroyOnLoad` root on capture, so their references survive scene reloads.
  - `SensorManager.wakeBubbleId` and `knuckleID` are set as side effects of `ReadWeaponData()`. DTO restore skips that coroutine, so both IDs are snapshotted and restored explicitly. Without this, wake bubbles fall back to weapon 0 (`WP Noisemaker`, drop interval 0, lifetime 120), spawning hundreds of markers per second and spiking CPU.

## Install / 安装

1. Install BepInEx 5.4.x (Unity Mono x86) for Cold Waters.
2. Build from source (see below) and copy `bin/DtoDataCache.dll` into `Cold Waters/BepInEx/plugins/`.
3. Launch once to generate `BepInEx/config/com.yuyu.coldwaters.dtodatacache.cfg`, then set `Enabled = true`.
4. Restart the game.

## Config / 配置

| Key | Default | Description |
|---|---|---|
| `Enabled` | `false` | Enable DTO snapshot caching. |
| `VerboseLog` | `false` | Log capture and restore events. |

## Build from source / 从源码构建

Edit the four `HintPath` entries in `DtoDataCache.csproj` to point to your own Cold Waters and BepInEx install paths, then:

```bat
dotnet build -c Release
```

Output: `bin/DtoDataCache.dll`.

Requires .NET SDK with `net35` targeting support and the `Microsoft.NETFramework.ReferenceAssemblies.net35` package.

## Known risks / 已知风险

- DTO restore also skips `ReadSystemData()` and other parsing coroutines. Parameters such as sonar/environment settings in `SensorManager`, distance settings in `MissionManager`, and `CampaignManager` config may remain at scene defaults instead of the values in the mod text files. No functional issue was observed in testing, but if you find such a parameter wrong, those fields need to be added to the snapshot, or the patch narrowed to skip only the two heavy coroutines (Weapon/Vessel).
- Tested on Cold Waters with Unity 5.4 / Mono / x86 and BepInEx 5.4.23.6.

## License

MIT
