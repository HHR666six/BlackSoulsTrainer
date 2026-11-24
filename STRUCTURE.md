# BLACK SOULS 完整数据结构逆向

> 本文档由逆向分析生成，记录了 BLACK SOULS (RPG Maker VX Ace) 的全部内部数据结构。

## 一、引擎与文件格式

| 项 | 值 |
|---|---|
| 引擎 | RPG Maker VX Ace (RGSS3) |
| 运行时 | `Game.exe` (x86) + `System\RGSS300.dll` |
| 脚本容器 | `Game.rgss3a`（RGSSAD v3，被 QoL 补丁重加密） |
| 引擎 DLL | 加壳（熵 8.000，节名 `.vxdata`/`.aspack`），运行时解密 |
| 存档格式 | Ruby Marshal 4.8，`.rvdata2` |
| 存档加密 | **无加密**，标准 Marshal |

## 二、存档文件结构

存档由**多个串联的 Marshal 流**组成，每个流以 `04 08`（版本 4.8）开头。

```
流 #0 @0x00   2 个键：characters, playtime_s
流 #1 @0x43   11 个键（完整游戏状态）
```

> 注意：早期解析器只读第一个流，因此看不到游戏数据。

### 流 #1 的 11 个游戏对象

| 键 | 类 | 字段数 | 说明 |
|---|---|---|---|
| `system` | Game_System | 18 | 系统设置、BGM、遇敌开关 |
| `timer` | Game_Timer | 3 | 计时器 |
| `message` | Game_Message | 15 | 对话窗口状态 |
| `switches` | Game_Switches | 1 | 全局开关（467 个）|
| `variables` | Game_Variables | 1 | 全局变量 |
| `self_switches` | Game_SelfSwitches | 1 | 独立开关 |
| `actors` | Game_Actors | 1 | **角色数据**（5 槽位）|
| `party` | Game_Party | 10 | **队伍/背包** |
| `troop` | Game_Troop | 8 | 敌军队伍 |
| `map` | Game_Map | 30 | 地图状态 |
| `player` | Game_Player | 53 | 玩家位置/朝向 |

## 三、Game_Party（背包与财富）

```
@in_battle       bool     是否战斗中
@gold            int      金钱            实测 99419
@steps           int      步数            实测 2030
@last_item       Game_BaseItem  最后使用的物品
@menu_actor_id   int      菜单角色 ID     实测 2
@target_actor_id int      目标角色 ID     实测 2
@actors          Array    队伍成员 ID     实测 [2]
@items           Hash     道具 {ID => 数量}
@weapons         Hash     武器 {ID => 数量}
@armors          Hash     护甲 {ID => 数量}
```

### 实测数据

```ruby
@items  = {1=>1, 3=>34, 4=>1, 6=>3, 14=>1, 16=>20, 18=>1,
           24=>1, 26=>2, 31=>1, 33=>1, 47=>2, 49=>2, 181=>1}   # 14 项
@weapons = {}                                                    # 0 项
@armors  = {77=>1}                                               # 1 项
@gold    = 99419
@steps   = 2030
```

> **重要**：`@items` / `@weapons` / `@armors` 是三个**独立**的 Hash。
> ID 77 属于 `@armors`（护甲），不在 `@items` 里。

## 四、Game_Actors（角色）

`@data` 是长度 5 的数组，每个槽位是 `Game_Actor` 或 `null`。

**Game_Actor 共 46 个字段**，关键数值：

```ruby
@actor_id     角色 ID
@level        等级
@class_id     职业 ID
@hp           当前 HP（存档记录值）
@mp           当前 MP
@tp           TP
@exp          经验值
@ap           能力点            实测 3864
@param_plus   能力加成 [MHP, MMP, ATK, DEF, MAT, MDF, AGI, LUK]
              实测 [830, 400, 83, 83, 89, 80, 83, 80]
@equips       装备数组（8 槽位）
@skills       已学技能 ID 数组
@states       状态数组
```

### 角色槽位实测

| 槽位 | actor_id | HP | MP | 说明 |
|---|---|---|---|---|
| 0 | — | — | — | `null`（空）|
| 1 | 1 | 9999 | 9999 | 满值角色（未上场）|
| 2 | 2 | 1216 | 500 | **玩家操作角色** |

### HP 的计算关系

游戏显示的 HP ≠ 存档的 `@hp`：

```
显示 HP = 受 @param_plus[MHP] 加成影响后，再钳制到上限
实测：存档 @hp=1216，@param_plus[0]=830，游戏显示 446
```

> 因此锁血不能只写 `@hp`，必须写内存中的**实时值**。

## 五、Game_System

```
@save_disabled / @menu_disabled / @encounter_disabled  各种禁用开关
@battle_count   战斗次数        实测 22
@save_count     存档次数        实测 3
@version_id     版本 ID
@battle_bgm     战斗 BGM
@frames_on_save 存档帧数
@bgm_on_save / @bgs_on_save
```

## 六、Game_Map

```
@map_id        地图 ID         实测 10
@display_x/y   显示坐标        实测 9.5 / 13
@tileset_id    图块集          实测 14
@events        事件表（17 个）
@vehicles      载具（3 个）
@screen        画面信息
@interpreter   解释器
@common_events 公共事件（14 个）
```

## 七、Game_Player

53 个字段，关键：

```
@x, @y         地图坐标        实测 19, 20
@real_x/y      实际坐标
@direction     朝向            实测 6
@move_speed    移动速度        实测 4
@character_name / @character_index   角色图
```

## 八、内存中的 Ruby 对象

### 数值编码

**Ruby Fixnum**：`raw = (value << 1) | 1`，必为奇数。

```
446  →  893  (0x37D)
115  →  231  (0xE7)
```

### st_table_entry（背包条目）

32 字节步长：

```
+0x00  [类标记 0x7Axxxxxx]
+0x04  [klass 0x88xxxxxx]
+0x08  [hash  高熵随机值]     ← 条目基址
+0x0C  [Fixnum 物品ID]
+0x10  [Fixnum 数量]
+0x14  0
+0x18  [next  桶链]
+0x1C  [ptr   交叉链接]
```

### 定位判据

- 全内存约 3.8 万个同构结构
- **只有 1 个簇**的条目之间存在互相引用（`next`/`ptr` 指向簇内）
- 必须排除孤立条目（`next`/`ptr` 全为 0 的 GC 孤儿）

### 角色对象

```
+0x00  [Fixnum MP]
+0x04  [Fixnum HP]     ← 紧邻，MP 在前
+0x08  0
+0x0C  [堆指针]
```

全内存约 1200 个同构结构（含怪物模板），**HP+MP 双值匹配可唯一确定**。

## 九、已确认的物品 ID

| ID | 名称 | 类别 |
|---|---|---|
| 1 | 未确认 | 道具 |
| 3 | 药草 | 道具 |
| 4 | 未确认 | 道具 |
| 6 | 眼药水 | 道具 |
| 14 | 灰色灵魂 | 道具 |
| 16 | 黑色灵魂 | 道具 |
| 18 | 未确认 | 道具 |
| 24 | 妖精的鳞粉 | 道具 |
| 26 | 强化石碎片 | 道具 |
| 31 | 屎块 | 道具 |
| 33 | 冰松脂 | 道具 |
| 47 | 万能钥匙 | 道具 |
| 49 | 糖果 | 道具 |
| 77 | 未确认 | **护甲** |
| 181 | 黑之灰 | 道具 |

> 名称来自"批量标记法"实测：将各物品写成唯一数量，对照游戏画面确认。

## 十、已解决的问题（存档驱动定位）

### 问题：内存中背包条目分散，分簇启发式只能找到 11/14 项

**根因**：真实背包条目散落在 `0x0DC00000 ~ 0x0DC80000` 约 512KB 范围内。

```
ID 3  @0x0DC41000      ID 1  @0x0DC16F20
ID 47 @0x0DC410E0      ID 4  @0x0DC58188   (相距 0x17188)
ID 181 @0x0DC41060     ID 18 @0x0DC2393C   (相距 0x1D6C4)
```

按 2KB 分簇只能覆盖中心的 11 项，外围的 1、4、18 被漏掉。

**解决方案：存档驱动定位**

1. 解析存档 `party.@items` 得到权威 `(ID, 数量)` 清单
2. 在内存全区域搜索精确匹配的 `(Fixnum ID, Fixnum 数量)` 对
3. 每个 ID 选最靠近主聚集区的那一处

**实测结果：14/14 全部定位，且全部可读写**

```
ID 1   1  @0x0DC16F28    ID 18  1  @0x0DC23944
ID 3   34 @0x0DC41008    ID 24  1  @0x0DC412C8
ID 4   1  @0x0DC58190    ID 26  2  @0x0DC41108
ID 6   3  @0x0DC417E8    ID 31  1  @0x0DC412E8
ID 14  1  @0x0DC41628    ID 33  1  @0x0DC41048
ID 16  20 @0x0DC416A8    ID 47  2  @0x0DC410E8
                          ID 49  2  @0x0DC41608
                          ID 181 1  @0x0DC41068
```

写入验证：ID 4 从 1 改为 55，游戏内立即生效。

### 关键事实：存档位置

存档在**游戏根目录**（`Save01.rvdata2`、`Save02.rvdata2`），不在 `Save` 子目录。

### 仍未解决

**物品名称与 ID 的自动关联**
游戏名在加密的 `$data_items` 数据库（`Game.rgss3a`），与背包 Hash 无内存关联标记。
当前靠"批量标记法"实测确认了 12 个 ID 的名称，新物品显示为 `物品#ID`。


## 十一、Game_Party 内存定位（灵魂/金钱）

### 实测确认的结构

在 `0x0DBA4F80` 处找到 `Game_Party` 对象本体：

```
0x0DBA4F80  [0]                       填充
0x0DBA4F84  [Fixnum @gold]            金钱/灵魂   ← 改这里
0x0DBA4F88  [Fixnum @steps]           步数
0x0DBA4F8C  [堆指针]
0x0DBA4F90  [Fixnum @menu_actor_id]   菜单角色
0x0DBA4F94  [Fixnum @target_actor_id] 目标角色
```

实测值：`@gold=99419`、`@steps=2030`、`@menu_actor_id=2`，三者与存档完全吻合。

### 为什么单值搜索不够

按值 `99419` 全内存搜索得到 4 处命中：

| 地址 | 写入后游戏反应 |
|---|---|
| `0x0D917D00` | 无反应（副本）|
| `0x0DA2138C` | 无反应（副本）|
| `0x0DB99D88` | 无反应（副本）|
| **`0x0DBA4F84`** | **立即生效（真身）** |

单个数值在内存中有大量副本，必须靠**结构三元组**判别：

```
gold 后面紧跟 steps，再隔一个指针是 menu_actor_id / target_actor_id
```

### 定位算法（PartyLocator）

1. 从存档读 `@gold`、`@steps`、`@menu_actor_id`
2. 内存搜索 `[Fixnum gold][Fixnum steps]` 相邻对
3. 校验 offset +0x0C / +0x10 是否为合法的 actor id
4. 三值同时匹配时结果唯一

**实测：精确定位到 `0x0DBA4F84`，写入 88888 立即生效。**

## 十二、RGSSAD v3 加密破解（完整物品名称表）

### 归档文件头

```
magic    "RGSSAD\0"   (7 字节)
version  03           (1 字节)
seed     u32 LE       实测 0x12F
```

### 破解出的解密方案（非标准变体）

**初始密钥**：`k0 = seed * 9 + 3`

**条目头（16 字节，每条目）：**

| 偏移 | 字段 | 解密方式 |
|---|---|---|
| +0x00 | offset | `u32 ^ k0` |
| +0x04 | size | `u32 ^ adv(k0)` |
| +0x08 | filekey | `u32 ^ adv(adv(k0))` |
| +0x0C | namelen | `u32 ^ k0` ← **用 k0，不是推进值** |
| +0x10 | name | `byte ^ (k0 >> (8*(i%4)))` ← **固定 k0，不推进** |

其中 `adv(k) = (k * 7 + 3) & 0xFFFFFFFF`

**数据解密（关键）：**

```
key = (filekey - 8) & 0xFFFF        ← 只取低 16 位！
out[i] = data[i] ^ (key >> (8 * (i % 4)))
每 4 字节：key = adv(key)
```

### 与标准 RGSSAD v3 的差异

| 项 | 标准 | 本变体 |
|---|---|---|
| namelen 密钥 | adv³(k0) | **k0** |
| 名称密钥 | 推进 | **固定 k0** |
| 数据密钥 | filekey | **(filekey - 8) & 0xFFFF** |

推测是 QoL 补丁或重发行版本修改了密钥派生。

### 破解验证

| 检查项 | 结果 |
|---|---|
| 归档条目数 | **197** |
| `Data\Items.rvdata2` 定位 | offset=0xCE2AD, size=98186 |
| 解密后文件头 | `04 08 5B 02` ✓ 有效 Marshal 4.8 |
| 物品数组长度 | **413** |
| 提取到名称 | **412 个**（1 个 null 槽位）|
| 与实测 11 个 ID 交叉验证 | **10/11 精确匹配**（1 个是「黒」vs「黑」用字差异）|

### 背包 14 项的完整名称

```ruby
1   = 药草瓶        24  = 妖精的鳞粉
3   = 药草          26  = 强化石碎片
4   = 解毒草        31  = 屎块
6   = 眼药水        33  = 冰松脂
14  = 灰色灵魂      47  = 万能钥匙
16  = 黑色灵魂      49  = 糖果
18  = 归还骨粉      181 = 黒之灰
```

**这解决了一直悬而未决的问题**：此前 ID 1、4、18 无法识别，现在全部有名称。

### 工具

- `tools/rgss3a-crack.mjs` — 解析归档目录（197 条目）
- `tools/extract-itemnames.mjs` — 提取并解密指定文件
- `tools/parse-items.mjs` — 解析 Items.rvdata2 提取名称
- `tools/gen-itemtable.mjs` — 生成 C# 内嵌表 `trainer/ItemTable.cs`
