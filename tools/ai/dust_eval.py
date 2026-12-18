"""
Measures the dust detector on a scan held out of training (dust_train.HELD; by default the one with 234422 in its name).

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\dust_eval.py tools\\ai-data [--soglia P] [--pesi PESI.pt] [--nome PARTE]

Synthetic defects are painted on patches of it, as in training, with a fixed seed: precision and recall of the marked
pixels. Then patches with nothing painted: the share of pixels marked there, outside what already looks like a real
defect (false alarms on grain and details).
"""
import glob
import os
import sys

import numpy as np
import torch

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import dust_train as dt  # noqa: E402


def main(data, cut, weights=None, name="234422"):
    torch.set_num_threads(os.cpu_count())
    path = [f for f in glob.glob(os.path.join(data, "*.bgr")) if name in f][0]
    img = dt.load(path)
    ignore = dt.ignore_mask(img)
    net = dt.DustNet()
    net.load_state_dict(torch.load(weights or os.path.join(data, "dustnet.pt"), weights_only=True))
    net.eval()
    dt.rng = np.random.default_rng(1234)
    size = 128
    h, w, _ = img.shape
    tp = fp = fn = 0
    clean_marked = clean_total = 0
    with torch.no_grad():
        for k in range(600):
            y0, x0 = dt.rng.integers(0, h - size), dt.rng.integers(0, w - size)
            patch = img[y0:y0 + size, x0:x0 + size]
            keep = ~ignore[y0:y0 + size, x0:x0 + size]
            if k < 300:
                painted, label = dt.defects(patch)
                if (label > 0).sum() == 0:
                    continue
            else:
                painted, label = patch, np.zeros(patch.shape[:2], np.float32)
            p = net(torch.from_numpy(np.ascontiguousarray(painted.transpose(2, 0, 1)))[None]).sigmoid()[0, 0].numpy()
            pred = p >= cut
            if k < 300:
                valid = (keep | (label > 0)) & (label >= 0)
                tp += int((pred & (label > 0)).sum())
                fp += int((pred & (label == 0) & valid).sum())
                fn += int((~pred & (label > 0)).sum())
            else:
                clean_marked += int((pred & keep).sum())
                clean_total += int(keep.sum())
    print(f"{os.path.basename(path)}, threshold {cut}: precision {tp / max(1, tp + fp):.2f}, recall {tp / max(1, tp + fn):.2f}, "
          f"marked on clean patches {clean_marked / max(1, clean_total) * 100:.3f} %")


if __name__ == "__main__":
    cut = float(sys.argv[sys.argv.index("--soglia") + 1]) if "--soglia" in sys.argv else 0.5
    main(sys.argv[1], cut, sys.argv[sys.argv.index("--pesi") + 1] if "--pesi" in sys.argv else None,
         sys.argv[sys.argv.index("--nome") + 1] if "--nome" in sys.argv else "234422")
