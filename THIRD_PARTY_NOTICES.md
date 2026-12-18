# Third-party notices

ScanGearTwo's own code is under the MIT licence (see `LICENSE`). The following third-party components are used or redistributed with it.

## AI models (`src/ScanGearTwo.AI/Models`)

| File | Model | Source | Licence |
|---|---|---|---|
| `realesr-general-x4v3.onnx` | Real-ESRGAN general x4 v3 (normal and "wdn" weights in one graph) | https://github.com/xinntao/Real-ESRGAN | BSD 3-Clause |
| `ffdnet-color.onnx` | FFDNet, colour | https://github.com/cszn/KAIR | MIT |
| `ddcolor-tiny.onnx` (from the release `modelli-1`) | DDColor tiny | https://github.com/piddnad/DDColor | Apache License 2.0 |

The three models were converted to ONNX by the scripts in `tools/ai` (`convert.py`, `convert_ddcolor.py`). The weights themselves are unchanged.

- **Copyright:** each model remains the work of its authors, under the licence of its original repository.
- **DDColor:** the full text of the Apache License 2.0 is at https://www.apache.org/licenses/LICENSE-2.0.

`dust-detect.onnx` and `wb-detect.onnx` are ScanGearTwo's own networks, trained by `tools/ai/dust_train.py` and `tools/ai/wb_train.py`, and are under the MIT licence. The white-balance network was trained on photos from the Unsplash Lite dataset (https://github.com/unsplash/datasets). The photos are not redistributed.

## Libraries (NuGet, not in the repository)

- **ONNX Runtime** (`Microsoft.ML.OnnxRuntime.Managed`, `Microsoft.ML.OnnxRuntime.DirectML`): MIT licence, https://github.com/microsoft/onnxruntime.
- **DirectML** (`DirectML.dll`): this file is redistributed in the installer under Microsoft's DirectML licence, https://www.nuget.org/packages/Microsoft.AI.DirectML.

## Not included

Canon's driver, firmware, tables and USB captures are not part of this repository. They are not redistributed by the installer either. ScanGearTwo reads `CNQL3203.DLL` at run time from Canon's official driver package, which the user downloads from Canon.
