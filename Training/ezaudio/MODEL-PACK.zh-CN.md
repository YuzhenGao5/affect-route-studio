# Affect Route Studio 上游模型包 v1

在仓库根目录执行 `git lfs install` 和 `git lfs pull` 可取回 Models 目录里的七个 `affect-route-models-v1.part…bin` 模型分片。保留文件名并放在同一个目录即可离线转移。总共 6,869,247,299 字节（6.40 GiB）。前六个分片各 1 GiB，第七个为 426,796,355 字节。分片内含原始模型字节，各模型的路径、大小、偏移、SHA-256、许可证及上游下载地址见清单。[模型清单](upstream-models-v1.json)

## 在另一台 Windows 电脑上使用

在项目根目录打开 PowerShell。已安装依赖的电脑只需要恢复权重，以下示例在本机完成校验与还原，使用 64 位 Python 3.12。将两个示例目录替换为实际路径。

```powershell
py -3.12 .\Training\ezaudio\model_pack.py restore --pack ".\Models" --data "D:\AffectToolkitData\ez-route"
```

首次安装时可以让安装器完成同一操作。Git、EzAudio 源码、PyTorch CUDA 和其余 Python 依赖需要网络或已有安装环境，模型权重直接从本地分片读取。已有权重会复核 SHA-256，文件完整时跳过写入。

```powershell
.\Training\ezaudio\Install-EzAudio.ps1 -DataDirectory "D:\AffectToolkitData\ez-route" -ModelPackDirectory ".\Models"
.\Training\ezaudio\Open-EigenScapeStudio.ps1 -Model solo -DataDirectory "D:\AffectToolkitData\ez-route"
```

恢复程序先核对所有分片，再对每个组装好的权重比对上游指纹，最后才写入正式路径。保留分片和恢复后的权重约需 12.80 GiB。首次安装还需要空间存放 Python 环境及 CUDA 安装文件。

## 内容与来源

| 项目 | 模型及用途 | 固定版本与许可 |
| --- | --- | --- |
| OpenSound EzAudio | EzAudio-L DiT 扩散生成器、能量条件 ControlNet、音频 VAE | [固定版本](https://huggingface.co/OpenSound/EzAudio/tree/58579e864ba3220a2962d3db4e11f903272bc999) · [官方 MIT 模型卡](https://huggingface.co/OpenSound/EzAudio) |
| Google FLAN-T5-large | 文本条件编码器的完整 safetensors、配置、SentencePiece 词表及特殊词元配置 | [固定版本](https://huggingface.co/google/flan-t5-large/tree/0613663d0d48ea86ba8cb3d7a44f0f65dc596a2a) · [官方 Apache-2.0 模型卡](https://huggingface.co/google/flan-t5-large) |

这七个分片保存上游原始文件，恢复后与发布版本逐字节一致。工具包的其他模型和运行资源随项目提供，包括 `Training/ezaudio/checkpoints` 中的两个 LoRA 及调制参数、`solo_rank_assets` 中的 YAMNet 分类器和词表、`Assets/Resources/AffectToolkit` 中的环境纹理模型、音频/触觉评估器与参考库，以及 `Training/ezaudio/grounded_bank` 中有来源标注的实录片段。单声源模式的声源选择另见项目内的 `Training/ezaudio/SOLO.zh-CN.md`。EzAudio 所需的网络结构配置由安装器从指定版本的上游源码中读取。[EzAudio 源码](https://github.com/haidog-yaqub/EzAudio/tree/86f18268117dde73bb274401c610e639e4a8fae1)

模型权利人保留原版权。随分片分发的 `upstream-model-licenses.txt` 包含 EzAudio 的 MIT 声明和 Google 模型采用的 Apache 2.0 许可原文。两者仅说明各自上游模型的许可。项目内的其他数据集与模型另有来源和许可说明。[EzAudio 许可](https://github.com/haidog-yaqub/EzAudio/blob/86f18268117dde73bb274401c610e639e4a8fae1/LICENSE) · [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0)
