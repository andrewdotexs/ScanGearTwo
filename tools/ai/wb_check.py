"""
Measures ways of finding a colour cast on scans (tools\\ai-data\\v3, slides inverted back): each picture is given
random casts (gains on the linear channels, up to ±30 %), and a good estimate of the gains must follow them. The error
is the angle between the gains found after the cast, times the cast, and the gains found before (0° = it saw exactly
the cast added). Methods: grey world, shades of grey (p 6), and DDColor: the gains that bring the picture to the
colours the network gives its lightness (all middle tones, or only those it sees as neutral).

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\wb_check.py PESI_DIR DATI_DIR [--quante N]
"""
import glob
import os
import sys

import numpy as np
import torch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import color_check as cc  # noqa: E402
import convert_ddcolor as cd  # noqa: E402

LUMA = np.array([0.2126, 0.7152, 0.0722])


def unit(g):
    return g / np.linalg.norm(g)


def angle(a, b):
    return np.degrees(np.arccos(np.clip(np.dot(unit(a), unit(b)), -1, 1)))


def grey_world(lin, p=1):
    m = ((lin ** p).reshape(-1, 3).mean(0)) ** (1 / p)
    return 1 / m


def middle(lab):
    return (lab[..., 0] > 15) & (lab[..., 0] < 92)


def ddcolor_gains(net, srgb, neutral_only):
    lab = cc.rgb_to_lab(srgb)
    grey = cc.lab_to_rgb(np.stack([lab[..., 0], 0 * lab[..., 0], 0 * lab[..., 0]], -1))
    with torch.no_grad():
        ab = net(torch.from_numpy(grey.transpose(2, 0, 1)).float()[None])[0].numpy().transpose(1, 2, 0)
    want = cc.to_linear(cc.lab_to_rgb(np.concatenate([lab[..., :1], ab], -1)))
    have = cc.to_linear(srgb)
    keep = middle(lab) & (have.min(-1) > 0.002) & (want.min(-1) > 0.002)
    if neutral_only:
        calm = keep & (np.hypot(ab[..., 0], ab[..., 1]) < 8)
        if calm.sum() > 0.03 * keep.sum():
            keep = calm
    r = np.log(want[keep]) - np.log(have[keep])
    return np.exp(np.median(r, axis=0))


def main(weights, data, count):
    torch.set_num_threads(os.cpu_count())
    net = cd.DDColor()
    net.load_state_dict(cd.fold_spectral(torch.load(os.path.join(weights, "pytorch_model.bin"), map_location="cpu",
                                                    weights_only=True)))
    net.eval()
    rng = np.random.default_rng(5)
    files = sorted(f for f in glob.glob(os.path.join(data, "*.bgr")) if "scansione" not in f)
    files = [files[i] for i in rng.choice(len(files), min(count, len(files)), replace=False)]
    methods = {
        "mondo grigio": lambda s: grey_world(cc.to_linear(s)),
        "sfumature di grigio p6": lambda s: grey_world(cc.to_linear(s), 6),
        "DDColor, toni medi": lambda s: ddcolor_gains(net, s, False),
        "DDColor, solo neutri": lambda s: ddcolor_gains(net, s, True),
    }
    errors = {m: [] for m in methods}
    shifts = {m: [] for m in methods}
    for path in files:
        name, size = os.path.splitext(os.path.basename(path))[0].rsplit("_", 1)
        w, h = map(int, size.split("x"))
        bgr = np.fromfile(path, np.uint8).reshape(h, w, 3)
        if name.endswith("-dia"):
            bgr = 255 - bgr
        srgb = cc.resize(bgr[:, :, ::-1] / 255.0, 512, 512)
        lin = cc.to_linear(srgb)
        before = {m: f(srgb) for m, f in methods.items()}
        for _ in range(2):
            cast = np.exp(rng.uniform(-0.3, 0.3, 3))
            cast /= LUMA @ cast
            casted = cc.to_srgb(lin * cast)
            for m, f in methods.items():
                errors[m].append(angle(f(casted) * cast, before[m]))
        for m in methods:
            shifts[m].append(angle(before[m], np.ones(3)))
        print(name, " ".join(f"{np.mean(errors[m][-2:]):.1f}" for m in methods), flush=True)
    for m in methods:
        e = np.array(errors[m])
        print(f"{m}: errore medio {e.mean():.2f}°, mediano {np.median(e):.2f}°, 90° pct {np.percentile(e, 90):.2f}°; "
              f"correzione sulle scansioni così come sono: media {np.mean(shifts[m]):.1f}°")


if __name__ == "__main__":
    n = int(sys.argv[sys.argv.index("--quante") + 1]) if "--quante" in sys.argv else 16
    main(sys.argv[1], sys.argv[2], n)
