# Cold Waters DTO 数据缓存

[English](README.en.md)

面向《冰冷海域》(Cold Waters) 的 BepInEx 插件：把首次加载后解析好的数据表快照成纯 DTO 对象，回主菜单时直接恢复，跳过重复的文本解析，把重载时间从约 6.8 秒降到约 0.58 秒（约 12 倍）。

## 实测效果

| 场景 | 首次加载 | 回主菜单重载 |
|---|---:|---:|
| 原版 | ~6.8 秒 | ~6.8 秒 |
| 仅启用 DTO | ~6.8 秒 | **0.58 秒** |

## 工作原理

- 首次加载时，`Patch_LoadScreen.Postfix` 包装加载协程，在结束时通过反射把 `Database` 的 9 个数据字段（舰艇、武器、深弹、声呐、飞机、对抗措施、子系统、雷达、空投声呐 buoy ID）快照成纯 DTO 容器。
- 后续重载时，`Patch_LoadScreen.Prefix` 清空加载协程字典，注入单个 `DTO Restore` 协程，从快照重建数据表。
- 解析阶段的两处副作用也一并处理：
  - `countermeasureObject` / `depthChargeObject` 的场景实例（共 49 个）在捕获时移入 `DontDestroyOnLoad` 根节点，引用得以跨场景存活。
  - `SensorManager.wakeBubbleId` 和 `knuckleID` 是 `ReadWeaponData()` 的副作用，而 DTO 恢复会跳过该协程，因此这两个 ID 被单独快照并恢复。缺少这一步时，尾流气泡会退回 0 号武器 `WP Noisemaker`（投放间隔 0、寿命 120），每秒生成数百个标记并导致 CPU 飙升。

## 安装

1. 为 Cold Waters 安装 BepInEx 5.4.x（Unity Mono x86）。
2. 从源码构建（见下文），把 `bin/DtoDataCache.dll` 复制到 `Cold Waters/BepInEx/plugins/`。
3. 启动一次游戏生成配置文件 `BepInEx/config/com.yuyu.coldwaters.dtodatacache.cfg`，把 `Enabled` 改为 `true`。
4. 重启游戏。

## 配置

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `Enabled` | `false` | 是否启用 DTO 快照缓存。 |
| `VerboseLog` | `false` | 是否记录捕获与恢复事件。 |

## 从源码构建

修改 `DtoDataCache.csproj` 中的 4 处 `HintPath`，指向你自己的 Cold Waters 与 BepInEx 安装路径，然后：

```bat
dotnet build -c Release
```

输出为 `bin/DtoDataCache.dll`。

需要支持 `net35` 目标的 .NET SDK，以及 `Microsoft.NETFramework.ReferenceAssemblies.net35` 包。

## 已知风险

- DTO 恢复同时跳过了 `ReadSystemData()` 等解析协程。`SensorManager` 的声呐/环境参数、`MissionManager` 的距离参数和 `CampaignManager` 配置可能停留在场景默认值，而非 mod 文本文件中的值。测试中未观察到功能异常；如果发现某参数不对，需要把相应字段纳入快照，或把 patch 收窄为仅跳过两个耗时协程（Weapon/Vessel）。
- 已在 Unity 5.4 / Mono / x86 与 BepInEx 5.4.23.6 的 Cold Waters 上测试。

## 许可证

MIT
