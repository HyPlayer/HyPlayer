# 单行展示与逐字特效设计

本提案延续[歌词渲染评审](LyricRendering.md)中的行级 MVVM。目标是让同一个 TextRenderingLyricLine 既能出现在滚动列表，也能作为全屏唯一的一句歌词。给一个长音加旋转时无需改选行逻辑，切回列表时无需重新解析 ALRC。

## 先确定用户能看到什么

建议将单行模式第一版定义为**一条正文占一条物理行**。短句居中，长句沿水平方向跟随唱到的位置。译文、音译和伴唱仍保留在数据中，默认不另起一行。切回列表恢复原设置。如果将来需要“一句正文带译文”，可给同一展示方式增加辅助层选项。

| 独立选择 | 例子 | 负责的位置 |
| --- | --- | --- |
| 展示方式 | 滚动列表、单行 | LyricRenderView 内选择可见行、锚点、裁剪和输入规则 |
| 行的呈现 | 入场、退场、整体透明度、辉光、透视 | RenderingLyricLine.Render 的公共部分 |
| 字词的表演 | 扫光、抬升、回弹、旋转、长音拉开字距 | 文本行的排版结果、动画采样和 FocusedLyricTextRenderer |

三者可以组合。默认列表继续使用 SoftDepth 和 SoftLift。单行可以先用相同的 SoftLift 验证复用，再增加专属预设。预设可以同时给出几组推荐值，不能让效果代码通过检查当前页面决定行为。

## 现有对象怎么用

```text
ALRCLine / ALRCWord / ALRCStyle
           ↓ LrcConverter
RenderingLyricLine 及其子类                      每个宿主一套
           ↓ LyricRenderView 采样时钟、更新行状态
           ├── 列表展示   当前组、滚动、可见区、预览
           └── 单行展示   选一行、预排下一行、跟随当前词
           ↓ 可见行及其位置、裁剪、入退场进度
RenderingLyricLine.Render → TextRenderingLyricLine.RenderCore
           ↓
共享排版数据 → 词与字形动画采样 → Win2D 直接绘制
```

保留 ALRCLine 与 RenderingLyricLine 的来源关系。单行是视图对同一批行的展示选择，无需增加 SingleLineRenderingLyricLine 子类或第二份歌词文档。翻译可见性、宽度和设备可以因窗口而异，两个宿主不能共用持有画刷、布局及焦点状态的行实例。

### 视图决定谁上屏

在 [LyricRenderView.DrawCore](../HyPlayer/LyricRenderer/LyricRenderer.cs#L419) 内先应用帧间变更和时间状态，再确定要排版的行，最后根据实测尺寸定位。当前由 [ScrollingLyricPresentation](../HyPlayer/LyricRenderer/ScrollingLyricPresentation.cs) 决定预排顺序和可见行，由 [LyricLayoutQueue](../HyPlayer/LyricRenderer/LyricLayoutQueue.cs) 跟踪每行待处理的排版变更。列表保留现有滚动计算器。单行绕过全曲 Y 坐标计算、弹簧和列表滚动，不通过把其他行透明度设为零来实现。

建议先保留 LyricRenderView 的外部调用方式，内部只让两种展示逻辑回答两个问题。

1. 在当前时刻，需要准备哪些行？列表提供当前组、预览区域和缓冲行，单行提供当前行和下一个展示候选。
2. 排版完成后，哪些行要画在哪里？沿用现有可见集合和位置缓冲，补充裁剪、行透明度和过渡信息。所有权变化时显式将离场行的 Rendering 设为 false。

单行的下一句可以排版，但不进入可见集合、不响应点击、也不提前改变 IsActive。将“正在唱”“正在展示”“已备好布局”分别处理。避免为每帧构造新的场景树、行 VM 或字形对象列表。

### 一屏一句的选择规则

先按时间边界构建互不重叠的展示区间，合并相邻且选中同一行的区间。正常播放用游标，Seek 或首次打开用二分，均得到同一结果。选行只依赖歌词和选项，避免两个重叠声部随播放历史来回跳。以下规则是首版建议。

| 场景 | 建议行为 |
| --- | --- |
| 主唱和伴唱同时活动 | 优先有正文的主唱。利用 ParentLineId 和 Background 样式分别识别从属关系和声部，不将两者等同。只有伴唱时可展示伴唱 |
| 两个主唱重叠 | 优先开始较早且还在唱的行，同起点按组序和原始行号稳定选择。前一句有效词已结束而下一句正在唱时可让位，避免延长的行尾占住屏幕 |
| 短空档 | 上一句在空档内收尾，下一句可提前显现，任一帧最多一条正文。前后句无空档时直接交接，优先保证首字、尾字可读 |
| 前奏、长间奏、歌曲结束 | 可复用已有 ProgressBarRenderingLyricLine 或留空。ActionLyricLine 不参与自动选句，仍保留在列表中 |
| 无逐字时间 | 复用现有推断或整句模式。推断词不自动触发强长音特效。完全无时间信息时沿用宿主选行或显示静态内容 |
| 手动跳转、切歌、切展示方式 | 直接定位到目标行与词，清理旧尾光、预览和横移历史。切歌按歌词版本丢弃旧结果。切模式保留当前播放时刻 |

[FindGroupAt](../HyPlayer/LyricRenderer/ScrollingLyricPresentation.cs#L290) 选择列表滚动锚点，空档会取未来组，组内也可能有多条活动行。单行不能直接显示 CurrentLyricLine。共享同一份事件索引，列表从中选择组，单行从中选择展示行。选中行在开唱前或唱完后可保持可见；需要提前入场时由行呈现参数选择动态绘制，避免当前 [RenderCore](../HyPlayer/LyricRenderer/LyricLineRenderers/TextRenderingLyricLine.cs#L68) 的闲置缓存分支跳过动画。

### 长句的排版与跟随

- 让 LyricTextLayoutRequest 带上换行方式。单行禁用 Win2D 自动换行，同时绕过 [WrapText](../HyPlayer/LyricRenderer/Text/Win2DLyricTextLayouter.cs#L364) 手动插入换行的路径。原文自带换行时仅在显示副本归一化空白，保留源位置映射。布局缓存键纳入换行方式，不能仅靠 KeepsLayoutAt 判断跨模式复用。
- 普通短句按实际墨迹范围居中。为最大位移、旋转、缩放、发光预留边缘空间，动画不改变排版宽度、行高或跟随目标。超长行保留整句塑形结果，仅画进入视口和效果余量的字形段，避免整句尺寸的离屏位图。
- 使用未变换的词边界计算横移。在第一词和最后一词处夹紧到首尾留白，中段让当前词保持在阅读区域，允许轻微滞后。预计算位置关键点并按绝对歌词时间平滑采样。扫光提前量和字形弹跳不会拖动视口。纯 RTL 反转阅读方向，混排沿实际词范围定位，避免按字符索引线性滚动。
- 同一句内的长音应能稳住画面，停顿不持续匀速横移。没有可信词时间时，优先适度缩小字号，再按推断的词范围跟随。窗口变窄时从同一播放时间重新定位，无需从头滚动。

## 逐字效果如何扩展

### 保留三个粒度

**词决定时间。** 一个 ALRCWord 可包含多个汉字、一个英语音节或空白。保留真实词时间，推断结果标记来源。按歌或按词指定特殊效果时，引用原始行和词或源文本范围，不能持久化某次排版生成的字形序号。

**字形簇决定能独立画多小。** 复用 LyricGlyphCluster、字体回退与字形位置，确保连字、组合附标和 emoji 不被 UTF-16 索引拆开。一个簇覆盖多个词时只绘制一次，保留覆盖区间。兼容预设沿用首词规则，新预设可按覆盖时间并集取进度。修正词归属后应重新确认词内序号和数量，当前 RepairTokenMappings 位于 FinalizeClusterIndexes 之后。

**视觉行决定空间。** 复用 [DirectLyricVisualLine](../HyPlayer/LyricRenderer/Text/DirectLyricDrawingData.cs#L9) 的字形范围、方向与扫光时间线。跨行的一个词仍共享词时钟，扫光按各段宽度分配时间。列表和单行共享同一套采样规则，排版结果可以不同。

### 计划、采样、绘制

1. **准备计划。** 在现有 PrepareDirectDrawing 旁复用扫光时间线和 LyricEmphasisPlan，记录词到簇的映射、局部中心、入场顺序和可合批区间。仅与字形有关的数据随排版生成。逐字延迟与动作窗口可按预设单独计算，拖动抬升高度不需要重排。只为即将使用动态效果的行准备昂贵数据。
2. **根据时间采样。** 每帧读取一次 PreciseLyricTime。按词时间和词内序号采样字形。保留现有 Hold、Pulse、Auto 阈值和结束延长公式。入场、跟唱、长音、退场有独立的时间窗口。随机散开使用固定种子，暂停和 Seek 后同一时刻得到同一个结果。
3. **提交绘制。** [LyricGlyphDrawState](../HyPlayer/LyricRenderer/Text/LyricGlyphDrawState.cs) 只保留 DrawGlyphRun 实际读取的字体、字形、原点、方向和测量信息。旋转、辉光等效果由 LyricGlyphPose 提供。基础字形数据只读，帧内额外传递轻量值，按需合批。矩阵、画刷和图像效果由绘制器处理，动画采样代码不接触 CanvasDrawingSession。

### 已实现的逐字效果组合

[LyricGlyphAnimation](../HyPlayer/LyricRenderer/Text/LyricGlyphAnimation.cs) 在每个文字层读取一次时间和设置。每个字形簇产出一份着色结果和一份姿态。扫光每个视觉行采样一次，混排时按 span 取边界。普通逐词高亮交叉绘制两次，退场时先混合颜色再绘制一次。运动效果无需分辨这些着色路径。

[LyricGlyphEffects](../HyPlayer/LyricRenderer/Text/LyricGlyphEffects.cs) 按声明顺序组合无状态效果。默认顺序是 Lift、LongNote。以下示例说明如何在一个视图里插入额外旋转。它没有注册到应用预设，也没有增加单行模式。

```csharp
internal sealed class Turn : LyricGlyphEffect
{
    internal override void Apply(in LyricGlyphFrame frame, in LyricGlyphSample glyph,
        ref LyricGlyphPose pose)
    {
        if (frame.Layer != LyricTextLayer.Lyric || !glyph.HasToken) return;
        var t = glyph.ProgressAt(frame.TimeMs, overlap: 0.7f);
        if (t <= 0 || t >= 1) return;
        var angle = 0.06f * MathF.Sin(t * MathF.PI) * frame.Focus;
        pose.Then(Matrix3x2.CreateRotation(angle, glyph.Center));
    }
}
```

在视图启动绘制前配置一次即可。已有设置继续控制抬升和长音的开关及参数。效果实例不写入配置文件。

```csharp
view.Context.GlyphEffects = new LyricGlyphEffects(
    LyricGlyphEffects.Lift, new Turn(), LyricGlyphEffects.LongNote);
```

- `ProgressAt` 默认整词共用时间。将 overlap 设为 0 时按词内字形簇依次推进，设为 1 时同时推进。无词映射时使用整行起止时间，效果可根据 HasToken 跳过。推断词与真实词由 frame.HasRealWords 区分。
- `LiftBy` 累加沿基线上方的位移，在局部矩阵之前应用。`Then` 依次右乘矩阵，旋转和位移交换顺序会产生不同结果。字形和光晕共用变换，进入下个字前恢复绘制会话。
- `Fade` 将各贡献限制到 0 到 1 再相乘。完全透明跳过绘制，半透明字形用一层统一处理扫光、正文和光晕。普通抬升不需要单独的透明图层。`AddGlow` 分别取强度和半径的最大值，只提交一次光晕。
- `KeepsTailAlive` 用于主文在正常焦点淡出后仍需绘制的情形。它和 Apply 使用相同的绝对时间范围。长音可以在 Focus 已为零时继续，普通抬升随 Focus 一起回落。默认音译仍只跟随高亮，翻译仍用静态层。
- 新效果只接触数值输入，不持有画布、设备、上一帧位置或可变随机数。需要全新绘制能力时，先定义姿态通道与合成规则，再由 [FocusedLyricTextRenderer](../HyPlayer/LyricRenderer/Text/FocusedLyricTextRenderer.cs) 统一提交。参见[组合和跳转测试](../HyPlayer.Playback.Tests/LyricGlyphEffectsTests.cs)。

### 后续单行模式的设计约束

| 通道 | 合成约定 |
| --- | --- |
| 位移、角度 | 按局部矩阵顺序组合，限定最大幅度。空间位移最终由行变换统一带走 |
| 缩放、透明度 | 分别相乘。字形围绕自身中心，整词围绕共享词中心。行透明度只应用一次 |
| 扫光和颜色 | 默认扫光保持视觉行连续，字形旋转后可将边界换算到局部坐标。新预设可显式选择随字形移动的局部扫光。颜色由一处合成 |
| 光晕、模糊和拖影 | 优先复用整行或词组的发光层，统一控制半径和层数。超预算先减少装饰，保留文字、时序和对比度 |
| 图层顺序 | 背后光晕 → 正文字形及扫光 → 前景点缀 → 整行变换与裁剪。位移过的字形和对应光晕共用变换 |

保留纯色相邻字形的合批快路径。仅当姿态、颜色或局部扫光不同才拆分。普通列表仍走直接绘制。单行特效也避免逐字逐帧创建 CanvasCommandList、RenderTarget 和模糊链。若以后加入粒子，可在计划中确定发射时间和初速度，按粒子年龄直接求位置，允许跳转时丢弃过期粒子。

### 两种预设怎样共用一套代码

| 环节 | 列表默认 SoftLift | 单行示例 |
| --- | --- | --- |
| 入场 | 保留原行级滚动 | 词内错峰淡入，上一句还在唱时让出入场时间 |
| 跟唱 | 连续扫光与现有 2 DIP 抬升 | 以字号为基准的上浮、轻微回弹、局部暖色扫光 |
| 长音 | 保留现有强调计划 | 慢速扩大词内间隔，重心居中，额外的光跟随当前词 |
| 退场 | 焦点衰减与尾光 | 利用空档渐隐，下一句到来时停止旧行提交 |

新预设按固定顺序组合已知数值效果。后续若需给个别词编排动作，可用歌词版本、行 ID 和词范围索引可选覆盖值。歌词重新匹配失败时回退预设。原始 ALRC 时间不被视觉偏移修改。

## 设置、生命周期和验证

- 展示方式属于宿主。展开页切单行不应改变小组件，设置预览使用独立视图并展示相同模式。单行默认关闭列表拖动，双击仍针对当前展示行。迷你播放器的 LyricRenderComposer 是另一条路径，后续按需接入共享绘制，保留原有快绘和居中行为。
- 沿用 LyricRenderSettings 的不可变数值配置。新增独立预设属性时兼容旧 JSON，同时更新 [Normalize](../HyPlayer/Features/Lyrics/Effects/LyricRenderSettingsService.cs#L59) 和 JsonDefaultContext 的源生成覆盖。禁止设置预览把单行参数覆盖到列表预设。资源节省模式使用运行时覆盖值，保留用户原选项。
- 在渲染帧边界统一应用展示方式、配置和设备变更。单行优先准备当前句，其次下一句，切换时释放不再使用的重资源。单行的 NeedsFrames 只考察本模式仍需处理的工作，避免列表遗留的待排版数阻止暂停。设备丢失后重建资源，同设备排版失败保留有效布局。
- 检查暂停、倍速、拖动进度、反复切换模式和窗口尺寸。歌词时钟驱动词和表演，画布时钟用于指针反馈及宿主过渡。列表默认预设做像素回归。单行模式检测每帧正文提交行数至多为一，主唱与伴唱选择稳定，编辑预设不触发无关排版，预排下一句不改变当前句。

## 推荐交付顺序

1. **先跑通纵向流程。** 在现有 LyricRenderView 中提供单行选择、单行排版和长句跟随，仍使用 SoftLift。用同一份歌词往返切换列表和单行，检查时间、命中和资源释放。
2. **用第二种效果检验抽象。** 把现有抬升和长音的采样从绘制分支收拢，保留默认结果。增加一个包含逐字旋转、缩放和词级发光的预设，验证无需改动选行、滚动和 ALRC 转换。
3. **用实测决定扩大范围。** 对比相同歌词的短句、超长句、快速连唱和中英阿混排。分别记录帧耗时分位数、字形提交次数、临时图层、托管分配和显存，再决定是否加入更复杂的光效、粒子和逐词覆盖编辑器。

## 本次离线样片的验证范围

样片使用本机 Release x64 输出中的 Win2DLyricTextLayouter、LyricGlyphCluster 和 Win2D DrawGlyphRun。四句合成时间数据分别试验了逐字上浮、轻微旋转、长句跟随和尾句扩张。长句的 17 个字形簇含间距约 1,737 DIP，视口宽 1,280 DIP。11 个抽样时刻切到其他时间再返回，读回的像素逐字节相同。

样片采用单独的时间选择与绘制循环，使用宽排版区演示横移，仅覆盖从左到右的中文，预先排版全部四句。它没有接入真实音频、ALRC 选行、列表切换或设备重建。视频的 60 fps 是离线编码参数，不能据此推断应用的实时帧率。
