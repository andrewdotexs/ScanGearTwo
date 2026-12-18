"""
Checks the DDColor network (convert_ddcolor.py) on scans already in colour: each one goes in grey, comes out coloured,
and is put beside the original in NAME-colori_WxH.bgr (8 bit BGR, for prepare_scans.ps1's counterpart or any viewer).
Also prints how far the colours found are from the true ones (mean |Δa|, |Δb| in Lab).

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\color_check.py PESI_DIR SCANSIONE.bgr [...] --out CARTELLA
"""
import os
import sys

import numpy as np
import torch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import convert_ddcolor as cd  # noqa: E402

WHITE = np.array([0.950456, 1.0, 1.088754])
M = np.array([[0.412453, 0.357580, 0.180423], [0.212671, 0.715160, 0.072169], [0.019334, 0.119193, 0.950227]])


def to_linear(s):
    return np.where(s <= 0.04045, s / 12.92, ((s + 0.055) / 1.055) ** 2.4)


def to_srgb(v):
    v = np.clip(v, 0, 1)
    return np.where(v <= 0.0031308, v * 12.92, 1.055 * v ** (1 / 2.4) - 0.055)


def rgb_to_lab(rgb):
    xyz = to_linear(rgb) @ M.T / WHITE
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16 / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], -1)


def lab_to_rgb(lab):
    fy = (lab[..., 0] + 16) / 116
    f = np.stack([fy + lab[..., 1] / 500, fy, fy - lab[..., 2] / 200], -1)
    xyz = np.where(f > 0.206893, f ** 3, (f - 16 / 116) / 7.787) * WHITE
    return to_srgb(xyz @ np.linalg.inv(M).T)


def resize(img, h, w):
    """Area average when shrinking (nearest index blocks), enough for a check."""
    ys = (np.arange(h + 1) * img.shape[0] / h).astype(int)
    xs = (np.arange(w + 1) * img.shape[1] / w).astype(int)
    rows = np.add.reduceat(img, ys[:-1], axis=0) / np.diff(ys)[:, None, None]
    return np.add.reduceat(rows, xs[:-1], axis=1) / np.diff(xs)[None, :, None]


def main(weights, paths, out):
    torch.set_num_threads(os.cpu_count())
    net = cd.DDColor()
    net.load_state_dict(cd.fold_spectral(torch.load(os.path.join(weights, "pytorch_model.bin"), map_location="cpu",
                                                    weights_only=True)))
    net.eval()
    os.makedirs(out, exist_ok=True)
    for path in paths:
        name, size = os.path.splitext(os.path.basename(path))[0].rsplit("_", 1)
        w, h = map(int, size.split("x"))
        rgb = np.fromfile(path, np.uint8).reshape(h, w, 3)[:, :, ::-1] / 255.0
        small = resize(rgb, 512, 512)
        lab = rgb_to_lab(small)
        grey = lab_to_rgb(np.stack([lab[..., 0], 0 * lab[..., 0], 0 * lab[..., 0]], -1))
        with torch.no_grad():
            ab = net(torch.from_numpy(grey.transpose(2, 0, 1)).float()[None])[0].numpy().transpose(1, 2, 0)
        err = np.abs(ab - lab[..., 1:]).mean(axis=(0, 1))
        print(f"{name}: |da| {err[0]:.1f}, |db| {err[1]:.1f}; chroma true {np.hypot(*lab[..., 1:].transpose(2, 0, 1)).mean():.1f}, "
              f"found {np.hypot(*ab.transpose(2, 0, 1)).mean():.1f}")
        coloured = lab_to_rgb(np.concatenate([lab[..., :1], ab], -1))
        sheet = np.concatenate([small, grey, coloured], 1)
        bgr = (np.clip(sheet, 0, 1)[:, :, ::-1] * 255 + 0.5).astype(np.uint8)
        bgr.tofile(os.path.join(out, f"{name}-colori_{bgr.shape[1]}x{bgr.shape[0]}.bgr"))


if __name__ == "__main__":
    args = sys.argv[1:]
    out = args[args.index("--out") + 1]
    paths = [a for a in args[1:] if a.endswith(".bgr")]
    main(args[0], paths, out)
