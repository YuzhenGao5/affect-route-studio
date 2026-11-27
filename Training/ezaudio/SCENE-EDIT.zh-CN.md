# 沿 VA 路线编辑现场声音

研究者可以保持同一场景、录音与随机种子，改变 VA 起终点或途经点，生成连续音景和触觉轨，再导出刺激与来源记录。默认启动器会打开 **实录引导扩散**。海岸、林地、城市街道和火车站均可选。[新版试听](../../Builds/Example/Grounded/index.html) · [启动器](Open-EigenScapeStudio.ps1)

## 旧版为何难以听出方向

旧版按每个五秒窗的目标 VA 从 NESSTI 选一条参考声，将该声音归一化到自身峰值的 25 点 RMS 包络交给 Energy ControlNet。三个窗口各自从噪声生成，场景文本提示固定。两条 11 秒反向路线的中窗都选到 cat，并复用了中窗的种子。四个场景 5–6 秒的音频均有 16,000 个逐点相同的样本。按模型输入可复现这个结果。四场景的中点状态确实应当相同，沿途变化的连续性则需要额外传入。[旧版窗参数](../../Builds/Example/EzAudio/routes/comparison.json) · [新旧实测](../../Builds/Example/Grounded/metrics.json)

## 三类声音数据各负责什么

| 来源 | 实际提取或控制什么 | 在输出中能听到什么 |
|---|---|---|
| NESSTI 的 110 条 1 秒环境声及群体 felt-VA 评分 | 读取原始 WAV，以 Welch 功率谱测量 80–250、250–1,000、1,000–4,000、4,000–8,000 Hz 四带能量。按频带减去库中位数，再按参考声去均值 | 每半秒取计划 VA，按距离给全部参考加高斯权重，带宽为 0.10 VA 单位。得到连续的参考频谱形状，向现场声转移每带最多 ±3.5 dB 的变化。每窗另有一条参考的能量包络进入模型。 |
| EigenScape 的现场录音 | 打包来自训练地点的 16 条现场实录，每场景四条，各取最初 30 秒。保留 24 位全向 W 声道，重采样至 24 kHz | 相同场景和路线种子固定两个背景及两个前景录音的播放顺序与起始位置。绝对播放时刻让相邻窗口使用相同的连续声源。唤醒度改变背景与较活跃前景的比例，以及存在感和整体声级。 |
| EzAudio-L、Energy ControlNet 和已有的 EigenScape LoRA | 编码该窗现场声，使用 VAE 后验均值，从 24 步 DDIM 调度的末六步做局部去噪。条件含场景提示、现场声包络与参考声包络。对照该录音的 VAE 重建与扩散编辑结果，在频率和时间上平滑差分，限制额外频带增益在 ±3 dB 内 | 将模型建议的宽带变化应用到现场声的复数频谱，保留录音的相位、细小瞬态和环境声纹。最高两个分析频带限制为只衰减。Unity 用生成后的声音包络调制触觉波形。 |

NESSTI 给的是**整条原声的群体感受评分**。把与目标邻近的参考声频谱迁移到场景，是可重复的创作规则。实际听者对新场景或音触组合的 felt-VA 需要独立测量。EigenScape 提供场景和录音来源，唤醒度到前景活动的映射由工具包设计。本次使用已有 LoRA，无新增训练轮次。[NESSTI 原论文](https://doi.org/10.1371/journal.pone.0073382) · [EigenScape 原库](https://doi.org/10.5281/zenodo.2628463) · [打包实录及许可](grounded_bank/manifest.json)

## 扩散库实际能做什么

- 项目本机已安装 EzAudio-L 的去噪主干、VAE、文本编码器和 Energy ControlNet。官方示例支持文本生成、能量参考生成，以及另一入口的掩码补绘。公开的 EzAudio ControlNet 权重目录提供 energy 权重。实录起始、路线检索与受限频谱编辑由本项目实现。[EzAudio 官方代码](https://github.com/haidog-yaqub/EzAudio) · [ControlNet 权重目录](https://huggingface.co/OpenSound/EzAudio/tree/main/ckpts/controlnet)
- AudioLDM 的论文展示过从录音做文字引导的风格迁移。Stable Audio Open 1.0 支持最长约 47 秒的 44.1 kHz 立体声，stable-audio-tools 的条件生成接口可以接受初始音频和噪声强度。两者均为可比较的编辑方向，本次成品运行 EzAudio。[AudioLDM 原论文](https://proceedings.mlr.press/v202/liu23f.html) · [Stable Audio Open 模型卡](https://huggingface.co/stabilityai/stable-audio-open-1.0) · [官方推理接口](https://github.com/Stability-AI/stable-audio-tools/blob/main/stable_audio_tools/inference/generation.py)

- Stable Audio 3 Small-SFX 有 4.33 亿参数，官方给出最长 120 秒，并提供初始音频、编辑强度、掩码补绘和续写。这使它适合比较长段音景编辑，本机实验使用上面的 EzAudio 路径。[官方模型说明](https://github.com/Stability-AI/stable-audio-3) · [音频编辑参数](https://github.com/Stability-AI/stable-audio-3/blob/main/docs/workflows/inference.md)

## 怎样核对路径确实生效

1. 用同一场景和种子播放下降和上升路线。两者由相同现场录音开始渲染。查看 0.5–2.5 秒与 8.5–10.5 秒之间的 RMS 变化，以及扣除整体声级后的高频能量占比。四个场景均在下降路线减小 RMS、上升路线增加 RMS。听感自然度、方向盲辨和实际感受属于三项不同的听者评估。[导出音频与指标](../../Builds/Example/Grounded/metrics.json)
2. 查看每个采样时刻的目标 VA、前三个邻近参考和四带相对值。比如下降到第 3 秒时，最近参考为 car，第 5.5 秒为 cat，第 8 秒为 cricket。音色变化由多个参考的加权谱决定。[下降检索轨迹](../../Builds/Example/Grounded/down-reference-trace.json) · [上升检索轨迹](../../Builds/Example/Grounded/up-reference-trace.json)
3. 在固定唤醒度 0 的附加对照里，海岸声源、种子和起始位置相同，仅改变输入效价（−0.35、+0.35）。两段已匹配响度。80–250 Hz 在这四带中的能量占比从 −3.66 变到 −4.84 dB，1–4 kHz 从 −13.37 变到 −11.09 dB。这个测试验证模型输入可以改变输出频谱。[试听](../../Builds/Example/Grounded/coast/fixed-arousal-valence.wav) · [频带与来源](../../Builds/Example/Grounded/coast/fixed-arousal-valence.json)
