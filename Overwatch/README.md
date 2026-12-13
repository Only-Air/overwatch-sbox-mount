# Overwatch mount for s&box

这个包把**你自己从《守望先锋》客户端抽出来的**资产接进 s&box：几何、骨骼、蒙皮权重、布料都在运行时构建，
包里不含任何游戏文件，也不碰游戏进程或反外挂。

## 为什么是"内容包"而不是直接读游戏目录

s&box 的 mount 代码里 **`System.IO` 是 Prohibited API**（编译直接报 `SB500`），
`InitializeContext` 只给 Steam 的文件系统（`GetFileSystem(appid)`），
所以编辑器里的 mount **读不到** `C:\Program Files (x86)\Overwatch` 下的 CASC。
（这条是实测结论，见仓库 `ow-mount/MODLOG.md` 续 4。）

能走的路是把转换结果放进 **s&box 数据目录**：`...\sbox\data\local\overwatch\`，
mount 用 `FileSystem.Data` 读，`Model.Builder` 在运行时组装模型。

## 装法

1. 转换（在你自己的机器上，读你买的游戏）：

```powershell
# 一次性编译工具
dotnet build ow-mount\tools\Convert\OwObj.csproj -c Release

# 模型 → OBJ + 骨骼 + 蒙皮权重
OwObj.exe <你的>\00000000F5B5.owmdl        # → .obj + .bones.json + .skin.bin
OwObj.exe <你的>\00000000F5BD.owmdl

# 动画 → 可播放二进制（可选）
OwObj.exe anim <你的>\Animations\**.owanimclip reaper_anim.anim.bin
```

2. 把产物丢进数据目录（文件名换成你的模型名）：

```
<sbox>\data\local\overwatch\
    reaper_body.obj
    reaper_body.bones.json
    reaper_body.skin.bin
    reaper_coat.obj
    reaper_coat.bones.json
    reaper_coat.skin.bin
    reaper_anim.anim.bin
    materials\ow\body.vmat
    materials\ow\coat.vmat
    materials\ow\textures\body_albedo.png
    materials\ow\textures\coat_albedo.png
```

3. 把本文件夹放到 `<sbox>\addons\overwatch\`（或者 `sbox-cli --project` 打开），
   在项目里就能看到 `overwatch` 这个 mount。

## 用起来

```csharp
// 带骨骼 + 蒙皮的模型（273 骨 / 33,804 顶点）
var rig = OwMountContent.LoadSkinned( "reaper_body" );
GameObject.Components.GetOrCreate<ModelRenderer>().Model = rig.Model;

// 每帧自己蒙皮（引擎的 GPU 蒙皮不吃运行时网格，必须 CPU 算）
rig.ApplyWorld( worldBoneTransforms );

// 会跟着骨骼甩的布料（袖子 / 风衣下摆）
var cloth = OwMountContent.LoadCloth( "reaper_coat" );
cloth.UpdateTargets( cloth.Twist( 20f ) );
cloth.Step( 1f / 60f );
cloth.Upload();

// 动画
var anim = OwMountContent.LoadAnim( "reaper_anim" );
anim.Play( rig, 0.4f );   // 秒
```

## 包里有什么

| 文件 | 作用 |
|---|---|
| `Code/Mount.cs` | `OverwatchMount : BaseGameMount` + `OwMountContent` 门面 |
| `Code/OwContent.cs` | 数据目录优先、挂载资源兜底的读取层（不用 `System.IO`） |
| `Code/OwSkinned.cs` | 模型 + 骨骼 + 权重，`Apply` / `ApplyWorld` 两种蒙皮 |
| `Code/SkinCloth.cs` | 骨骼驱动的布料（verlet + 边约束 + 锚点回拉） |
| `Code/Cloth.cs` | 纯位置约束布料（焊点 + 钉边），也能直接跑 OBJ |
| `Code/OwAnim.cs` | 读 `OWANIM01` 二进制、组合骨骼世界变换 |
| `Code/OwRuntime.cs` | 最简单的一条路：OBJ + bones.json → `Model` |
| `Code/CpuSkin.cs` | 小工具：单点/批量蒙皮、上传顶点缓冲 |
| `Code/StrapLab.cs` | 顶点布局与骨骼实验（`SkinVertexA/B`、`BonePoser`） |

## 已知限制

- **引擎蒙皮不生效**：`SkinnedModelRenderer` 不认运行时拼的 mesh 的 `BlendIndices/BlendWeight`，
  所以蒙皮和布料都是 CPU 算完再 `SetVertexBufferData`。身体 179,850 角顶点一次约 **18–20 ms**。
- **动画骨骼映射没对齐**：`.owanimclip` 的 215 根骨和模型 273 根只对上 116 根，
  且导出器给的是绝对 Y-up 变换，直接播会撕裂（见 `ow-mount/MODLOG.md` 续 13）。
  导出和读取代码都在，缺的是一张骨骼名映射表。
- **多材质**：代码按 submesh 分 `Mesh` 的能力有（`Mesh.AddSubMesh(material, ...)`），
  但目前每个模型只有 1 个 submesh，还没在真模型上验证过。
- 哈德逊（Hudson）的资产在国服是 BLTE 加密的，key 未公开。

## 许可

代码 MIT。游戏资产版权归暴雪/网易，本包不包含、也不分发任何游戏资产。
