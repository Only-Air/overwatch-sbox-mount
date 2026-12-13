# s&box 蒙皮实测结论（2026-12-12）

目标：让从守望先锋抽出来的模型在 s&box 里**骨骼带网格变形**，这样才能做布料（风衣）。

结论先说：**几何、骨骼、编译资产都通了，缺的是"骨骼驱动"这一环**。`SetBoneTransform` 在动画系统之外
不生效，`SkinnedModelRenderer` 需要一条真正的 skeleton 绑定。

## 1. 顶点布局的正确写法（这次的第一个发现）

老的 `mesh.CreateVertexBuffer(count, layout[], span)` 已经过时，编译器会提示：

```
'Mesh.CreateVertexBuffer<T>(int, VertexAttribute[], Span<T>)' is obsolete:
'Use CreateVertexBuffer without layout, use VertexLayout attributes on your vertex struct instead'
```

新写法是把属性打在结构体字段上（`Sandbox.VertexLayout` 的嵌套类）：

```csharp
public struct SkinnedVertex
{
    [VertexLayout.Position]        public Vector3 Position;
    [VertexLayout.Normal]          public Vector3 Normal;
    [VertexLayout.Tangent]         public Vector4 Tangent;
    [VertexLayout.Color]           public Color32 Color;
    [VertexLayout.TexCoord( 0 )]   public Vector4 TexCoord0;
    [VertexLayout.TexCoord( 1 )]   public Vector4 TexCoord1;
    [VertexLayout.BlendIndices(0)] public Color32 BlendIndices;   // 4 × u8
    [VertexLayout.BlendWeight(0)]  public Color32 BlendWeight;    // 4 × u8（归一化）
}
mesh.CreateVertexBuffer( verts.Count, verts.ToArray().AsSpan() );   // 不再传 layout
```

`VertexLayout` 的嵌套属性只有这些：`Position / Normal / Color / TexCoord / Tangent /
BlendWeight / BlendIndices`，每个都带一个可选 `int index`（纹理坐标/多套权重用）。

## 2. 两种权重格式的实测

同一块两骨骼"带子"（下半 100% root，上半 100% tip），并排放四种组合：

| 变体 | `BlendIndices` | `BlendWeight` | 结果 |
|---|---|---|---|
| A | `Color32`（u8×4，4 字节） | `Color32`（u8×4，4 字节） | ✅ 几何正常显示（绑定姿态） |
| B | `Color32` | `Vector4`（float×4，16 字节） | ❌ 几何被读错：拉成一块斜插到地下的长条 |

所以**引擎按字段类型算 stride**：`Vector4` 权重那一版和它自己算出来的布局对不上，整块网格就是垃圾。
要做浮点权重，得确认引擎侧的 stride，别混用。

变体的图：`shots/08-skinlab-variants.png`（左二正常，右一斜条）。

## 3. 骨骼能不能驱动网格？

- 模型用 `Model.Builder` 建、`AddBone(name, pos, rot, parentName)` 连好父子；`Model.Bones`、
  `Bone.Parent/Children`、`BoneCount` 都对（死神全身 273 根，名字与 `.owmdl` 一致）。
- `Model.Bones.GetBone("tip")`、`SkinnedModelRenderer.GetBoneTransforms(world)` 都能读。
- `SkinnedModelRenderer.SetBoneTransform(bone, transform)` **设置后读回来没变化**（world 仍等于绑定值），
  网格也不动。编辑态、play 态、新建/重新加载的资产都试过。
- `ModelRenderer` 能把带 273 骨骼的资产正常画出来；`SkinnedModelRenderer` 画同一份资产**什么都不画**
  （说明它切到了蒙皮路径，而那需要骨架绑定，不是只有骨骼列表）。
- 带 `BlendIndices/BlendWeight` 的网格用 `SkinnedModelRenderer` 是**会画**的（上面 A 变体），
  所以蒙皮渲染路径本身没问题，缺的是"谁来驱动骨骼"。

## 4. 顺带发现：运行时模型可以变成原生资产

`Model.SaveToVmdl()` 吐的是**编译后的模型二进制**（`MBUF / MDAT / CTRLS / DATA / RERL` chunk），
里面含骨架、材质路径、顶点布局（能看到 `position / normal / tangent / color / texcoord ×2 /
blendindices / blendweight` 这些属性名）。把它按 `.vmdl_c` 落到 `Assets/` 里就能直接 `Model.Load`：

```
运行时 Model.Builder（273 骨骼 + 179,850 顶点）→ SaveToVmdl() → reaper_rig.vmdl_c（14.4 MB）
Model.Load("models/ow/reaper_rig.vmdl_c") → Valid, BoneCount=273, 骨骼名 bone_0000/bone_03BD/...
```

`shots/07-compiled-rig-reaper.png` 就是这份资产的显示结果（`ModelRenderer`）。

## 5. 骨骼驱动：通了（2026-12-12 第二轮）

运行时 `SkeletonBuilder` → `ClipBuilder` → `GraphBuilder` 全部 `IsValid`，而且**必须挂到
`SkinnedModelRenderer.Animation.Graph`**（`Sandbox.Animation.Graph`，运行时图），
不是 `SkinnedModelRenderer.AnimationGraph`（资源类型 `Sandbox.AnimationGraph`，只吃 `.vanmgrph`）。

```csharp
var sb = new Animation.SkeletonBuilder();
sb.AddBone( "root", new Transform( new Vector3( 0, 0, 0.9f ), Rotation.Identity ), null );
sb.AddBone( "tip",  new Transform( new Vector3( 0, 0, 0.8f ), Rotation.Identity ), "root" );
var skeleton = sb.Create( "ow_skel" );

var cb = new Animation.ClipBuilder { Skeleton = skeleton, FrameRate = 30f };
cb.AddFrame( localTransformsFrame0 );
cb.AddFrame( localTransformsFrame1 );
var clip = cb.Create( "ow_clip" );

var gb = new Animation.GraphBuilder();
gb.WithSkeleton( skeleton );
var graph = gb.Create( gb.Pose( clip, gb.Constant( 1.0f ) ), "ow_graph" );  // 时间是秒

renderer.Animation.Graph = graph;
renderer.UseAnimGraph = true;
renderer.PlayAnimationsInEditorScene = true;
```

实测读回 `GetBoneTransforms(true)`，`tip` 的 Yaw 变成 **45.00°**，骨骼确实被驱动。

## 6. 引擎蒙皮不吃运行时网格（第二轮结论）

骨骼转到 45°，网格纹丝不动——运行时 mesh 和 `SaveToVmdl()` 出的 `.vmdl_c` 都一样。
`skinning_cs.shader` 靠 `BoneIdxOffset / BoneWeightOffset / VertexSize` 这些**编译期元数据**，
运行时拼的 mesh 没有这套东西，`BlendIndices/BlendWeight` 只是"写进去了但没人读"。

绕路（已验证）：**自己蒙皮 + 直接改顶点缓冲**。
`Mesh.SetVertexBufferData(Span<Vertex>)` + `Mesh.Bounds = ...` 在模型已进场景之后仍然生效。

- `Code/CpuSkin.cs`：`BonePose { BindPosition, PosePosition, PoseRotation }`，
  顶点 = `Σ w_i * (pose.Position + pose.Rotation * (v - bind.Position))`；
- 两骨"带子" bend 60° 实测顶点坐标与手算一致，截图 `shots/13-cpu-skin.png`；
- `Code/Cloth.cs` 是同一条路上做的位置约束布料（verlet + 距离约束 + 钉住一圈 + 每步上传），
  幕布 425 点 / 1,192 约束跑 120 帧有明显飘动（`shots/11-cloth-45.png`、`12-cloth-120.png`）。

## 7. 下一步怎么接（更新版）

1. 蒙皮数据落地：转换器把 `.owmdl` 里每顶点的 `boneIndices/boneWeights` 输出成 sidecar，
   运行时读进来配 `CpuSkin`，就能让 273 根骨骼真正带动 33,804 个顶点；
2. 布料：`CLTH` 的驱动骨链（死神风衣 57 根 fake hierarchy 骨已在 273 根里）用 verlet 算，
   再用 `CpuSkin` 转成顶点位移；或者直接对 merge 后的 coat 顶点做 PBD（`Cloth.FromObj` 已经能焊点）；
3. coat 的绑定空间和身体不是一套（`x -0.06..0.21, y ±0.65, z -1.56..-0.88`），
   要摆到身体坐标系里再钉衣领，`14-coat-cloth-mesh.png` 是它现在的样子。

## 8. 不要这么干（已经确认无效）

- FBX 导入：`OwObj fbx` 生成 6.6 MB、273 LimbNode + Skin + 273 Cluster 的 ASCII FBX 7.4，
  s&box 的 FBX 导入器**只吃到几何，`BoneCount=0`**，轴向也偏。
- 老式 `CreateVertexBuffer(count, layout[], span)`：能编译但过时，且 `Vector4` 权重会踩 stride 坑。
- 在 `run_csharp` 里直接写 `struct` 声明：**会让工具调用挂死**（编译错误路径卡住，两分钟没返回，
  只能杀 sbox-cli、重启编辑器）。顶点结构体放在工程 `Code/` 里编译。

## 9. 剔除包围盒来自骨骼，不来自网格（第三轮结论，2026-12-12）

`SkinnedModelRenderer` 的世界包围盒是**按骨骼世界坐标**算的。实测（游戏进程里反射）：

```
Model.Bounds            = 51.31 x 29.17 x 72.57    <- 网格本身，正确
SkinnedModelRenderer.LocalBounds = 0,0,0
SkinnedModelRenderer.Bounds      = size 0,0,0 在 prop 原点
```

只有一根位于原点的 root 骨时（第 6 节的单骨方案），包围盒退化成脚底的一个点：玩家走近、视线中心移到胸口，
那个点离开视锥 → 整只模型被剔除（碰撞体还在）；盯脚看时又回来。**这不是渲染或材质问题**。

修法：`OwSkinned.BuildAnchored()` —— 顶点位置做 k-means 得到 32 个锚点，每个顶点刚性绑到最近锚点（权重 1.0），
骨骼 = root + 32 根子骨，位置 = 各自的绑定位置、单位旋转。蒙皮是恒等变换（几何不动），但骨骼撑满模型，
包围盒就 ≈ 网格。验证：同一个 prop 的 `Bounds` 从 `0,0,0` 变成 `47.0 x 20.4 x 68.3`，贴脸 38 单位仍然可见。

推论（以后做动画时注意）：
- 想让剔除正确，**骨骼必须覆盖模型体积**；只把权重放到几根骨上，包围盒就会跟着缩水。
- 反过来，`Bounds` 可以用来快速自检"骨骼有没有撑开"：`renderer.Bounds.Size` 应该 ≈ `Model.Bounds.Size`。
- 物理（BoxCollider / hull）仍然读 `Model.Bounds`，锚点方案不影响碰撞。