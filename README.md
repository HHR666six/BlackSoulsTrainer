# BLACK SOULS 修改器

适用于 Windows 上的初代《BLACK SOULS》单机修改器。实时写入支持经验证的 32 位 RGSS300.dll。

## 快速开始

1. 从 Releases 下载 `BlackSoulsTrainer.exe`，或运行本地构建产物 `dist/BlackSoulsTrainer.exe`。
2. 点击「连接游戏」。标题画面可以提前连接。
3. 载入存档或开始新游戏后，修改器自动显示领队、经验、属性、灵魂和背包。
4. 要添加未持有的道具，先在游戏内保存并退出，再从「道具目录」启动游戏。读档后在地图或主菜单中搜索并添加。

「道具目录」使用临时游戏副本运行，存档仍由游戏在所选安装目录中读写。改动会随游戏内保存持久化。

## 功能

| 功能 | 说明 |
|---|---|
| 角色信息 | 显示当前领队的等级、累计经验、升级经验及战斗属性 |
| 锁定 HP／MP | 勾选后按游戏属性上限持续写入，切换角色或存档时解除 |
| 修改灵魂 | 修改当前队伍的灵魂，范围为 0 至 99,999,999 |
| 属性与倍率 | 修改攻击力、防御力、魔力、魔法防御、速度和运，查看九项战斗倍率 |
| 业力 | 读写初代游戏的业力，并刷新地图事件条件。道具编辑模式支持尚未初始化业力的新档 |
| 修改背包数量 | 显示当前道具、武器和防具，已有物品的数量可改为 1 至 99 |
| 道具目录 | 按名称、ID 和类别查找游戏数据库中的物品，由游戏处理添加和数量上限 |
| 物品名称 | 读取游戏数据库名称，道具支持自定义命名 |

## 项目结构

```
trainer/                     源码（C# / WinForms / .NET 8）
  GameMemory.cs              游戏进程识别与内存访问
  RgssRuntime.cs             已验证的 RGSS 对象读取
  LiveActorReader.cs         当前领队、存档、经验与属性
  LivePartyEditor.cs         当前队伍的灵魂、业力、背包和目录
  GameScripts.cs             生成临时游戏资源归档
  InventoryGame.cs           启动临时游戏并处理修改请求
  AddressLocator.cs          兼容模式 HP／MP 扫描
  BagLocatorV2.cs            兼容模式背包扫描
  SaveReader.cs              存档 rvdata2 解析
  SaveBagLocator.cs          存档驱动的背包定位编排
  PartyLocator.cs            Game_Party 定位（灵魂）
  ItemTable.cs               物品名称表（340 项，自动生成）
  ItemNames.cs               名称解析（内嵌表 + 用户自定义）
  MainForm.cs                UI

tools/                       物品名称导出和测试（Node.js）
  export-item-names.mjs      从 RGSSAD v3 归档生成 ItemTable.cs
  test-item-names.mjs        归档与 Ruby Marshal 解析回归检查

dist/                        发布产物
  BlackSoulsTrainer.exe      单文件自包含（58MB）

STRUCTURE.md                 完整逆向文档（数据结构与算法）
```

## 重新编译

需要 Windows、.NET 8 SDK 和 x86 .NET 8 Desktop Runtime。运行 `powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1`，脚本执行回归检查并构建自包含 win-x86 EXE。已缓存运行时包时可用 `-Offline`，该选项跳过联网依赖审计。

## 更新物品名称表

游戏更新或需要覆盖更多物品时：

```powershell
node tools/export-item-names.mjs "路径/Game.rgss3a"
node --test tools/test-item-names.mjs
```

## 多存档支持

修改器从游戏运行时读取当前存档槽位和角色数据。切档后会重新定位队伍与领队，返回标题时清空上一局的显示。

## 运行库兼容性

写入功能适用于已验证的 `RGSS300.dll`。其他可连接的初代运行库会进入只读兼容模式。兼容模式保留手动定位和存档属性查看，存档候选得分相同时留空属性。

详细的数据结构与算法见 [STRUCTURE.md](STRUCTURE.md)。
