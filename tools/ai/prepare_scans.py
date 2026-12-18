"""
Second half of preparing scans for dust_train.py, after prepare_scans.ps1: the raw pixels become 8 bit BGR with the
sRGB curve, NAME_WxH.bgr. Slides are inverted (their dust is dark; the detector looks for it on the inverted image, as
light defects) and trimmed on each side, where their mount may show; their names get "-dia".

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\prepare_scans.py GREZZI USCITA [--diapositive] [--bordo PX]
"""
import glob
import os
import sys

import numpy as np


def main(source, out, slides, trim):
    os.makedirs(out, exist_ok=True)
    for path in sorted(glob.glob(os.path.join(source, "*_*x*.*"))):
        base, ext = os.path.splitext(os.path.basename(path))
        name, size = base.rsplit("_", 1)
        w, h = map(int, size.split("x"))
        if ext == ".rgb48":
            rgb = np.fromfile(path, dtype="<u2").reshape(h, w, 3)
            bgr = ((rgb[:, :, ::-1].astype(np.uint32) + 128) // 257).astype(np.uint8)
        elif ext == ".bgr24":
            bgr = np.fromfile(path, dtype=np.uint8).reshape(h, w, 3)
        else:
            continue
        if slides:
            bgr = 255 - bgr[trim:h - trim, trim:w - trim]
            name += "-dia"
        oh, ow, _ = bgr.shape
        target = os.path.join(out, f"{name}_{ow}x{oh}.bgr")
        np.ascontiguousarray(bgr).tofile(target)
        print(os.path.basename(target))


if __name__ == "__main__":
    trim = int(sys.argv[sys.argv.index("--bordo") + 1]) if "--bordo" in sys.argv else 130
    main(sys.argv[1], sys.argv[2], "--diapositive" in sys.argv, trim)
