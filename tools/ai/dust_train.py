"""
Trains ScanGearTwo's own dust and hair detector, and exports it to ONNX.

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\dust_train.py tools\\ai-data src\\ScanGearTwo.AI\\Models [--passi N] [--da PESI.pt]

There are no labelled film scans, so the examples are made: crops of real scans (with their grain) get synthetic
defects painted in - specks, hairs, scratches, light as dust on a negative looks in the positive - and the network
learns to mark them. Real defects already in the scans would teach it to ignore dust, so pixels that look like one
(narrow, much lighter than around, toward white) are left out of the loss.

The network is a small U-Net (3 levels, 16-32-64 channels). Input: RGB from 0 to 1 with the sRGB curve, height and
width multiples of 8. Output: the probability of a defect per pixel. Dark defects (slides) are found on the inverted
image.
"""
import glob
import math
import os
import sys
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

PATCH = 128
HELD = ("234422", "123504-2")   # kept out of training for dust_eval.py: a negative and a slide
rng = np.random.default_rng(7)


# ---- Data ----

def load(path):
    name = os.path.basename(path)
    w, h = map(int, name.rsplit("_", 1)[1].split(".")[0].split("x"))
    bgr = np.fromfile(path, dtype=np.uint8).reshape(h, w, 3)
    return bgr[:, :, ::-1].astype(np.float32) / 255


def shift_min_max(a, r, fn):
    """Min or max over a (2r+1) square, separable, edges repeated."""
    for axis in (0, 1):
        p = np.pad(a, [(r, r) if i == axis else (0, 0) for i in range(2)], mode="edge")
        n = a.shape[axis]
        out = np.take(p, range(0, n), axis=axis)
        for k in range(1, 2 * r + 1):
            out = fn(out, np.take(p, range(k, k + n), axis=axis))
        a = out
    return a


def ignore_mask(img):
    """Pixels to leave out of the loss: what looks like a real light defect already in the scan, widened."""
    y = img @ np.array([0.25, 0.625, 0.125], np.float32)
    soft = y.copy()
    for _ in range(2):
        soft = (np.roll(soft, 1, 0) + 2 * soft + np.roll(soft, -1, 0)) / 4
        soft = (np.roll(soft, 1, 1) + 2 * soft + np.roll(soft, -1, 1)) / 4
    opened = shift_min_max(shift_min_max(soft, 5, np.minimum), 5, np.maximum)
    top = soft - opened
    white = np.percentile(soft, 99.5)
    middle = np.median(soft)
    suspect = (top > 0.08) & (soft > middle + 0.6 * (white - middle))
    return shift_min_max(suspect.astype(np.float32), 3, np.maximum) > 0


def blur(a, sigma):
    if sigma <= 0.05:
        return a
    r = max(1, int(math.ceil(3 * sigma)))
    k = np.exp(-0.5 * (np.arange(-r, r + 1) / sigma) ** 2)
    k /= k.sum()
    a = np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode="edge"), k, "valid"), 0, a)
    return np.apply_along_axis(lambda v: np.convolve(np.pad(v, r, mode="edge"), k, "valid"), 1, a)


def stamp(alpha, x, y, radius, value=1.0):
    """A soft disc into alpha (max)."""
    h, w = alpha.shape
    r = radius + 1.5
    x0, x1 = max(0, int(x - r)), min(w, int(x + r) + 1)
    y0, y1 = max(0, int(y - r)), min(h, int(y + r) + 1)
    if x0 >= x1 or y0 >= y1:
        return
    yy, xx = np.mgrid[y0:y1, x0:x1]
    d = np.sqrt((xx + 0.5 - x) ** 2 + (yy + 0.5 - y) ** 2)
    a = np.clip(radius + 0.5 - d, 0, 1) * value
    alpha[y0:y1, x0:x1] = np.maximum(alpha[y0:y1, x0:x1], a)


def speck(alpha):
    h, w = alpha.shape
    cx, cy = rng.uniform(0, w), rng.uniform(0, h)
    size = rng.choice([rng.uniform(0.6, 2), rng.uniform(2, 6), rng.uniform(6, 15)], p=[0.5, 0.35, 0.15])
    # A lumpy blob: a few discs around the centre (more on a large one).
    for _ in range(rng.integers(1, 5) + (int(size) if size > 6 else 0)):
        stamp(alpha, cx + rng.normal(0, size * 0.5), cy + rng.normal(0, size * 0.5), size * rng.uniform(0.5, 1))


def hair(alpha):
    h, w = alpha.shape
    x, y = rng.uniform(0, w), rng.uniform(0, h)
    angle = rng.uniform(0, 2 * math.pi)
    turn = rng.normal(0, 0.06)
    width = rng.uniform(0.4, 1.4)
    n = int(rng.uniform(15, 200))
    fade = rng.uniform(3, 30)   # its ends often fade out
    for t in range(n):
        stamp(alpha, x, y, width, min(1.0, 0.25 + min(t, n - 1 - t) / fade))
        angle += turn + rng.normal(0, 0.05)
        x += math.cos(angle)
        y += math.sin(angle)


def scratch(alpha):
    h, w = alpha.shape
    vertical = rng.random() < 0.7   # along the film, mostly
    width = rng.uniform(0.4, 1.0)
    pos, slope = rng.uniform(0, w if vertical else h), rng.normal(0, 0.03)
    for t in range(0, h if vertical else w):
        p = pos + slope * t
        stamp(alpha, p, t, width) if vertical else stamp(alpha, t, p, width)


def defects(img):
    """Paints synthetic defects into a patch. Returns the patch and the label (1 = defect, -1 = too faint to say)."""
    h, w, _ = img.shape
    alpha = np.zeros((h, w), np.float32)
    n = rng.choice([0, 1, 2, 3, 5, 8], p=[0.25, 0.25, 0.2, 0.15, 0.1, 0.05])
    for _ in range(n):
        kind = rng.choice(3, p=[0.6, 0.3, 0.1])
        one = np.zeros_like(alpha)
        (speck, hair, scratch)[kind](one)
        one *= rng.uniform(0.25, 1.0)   # how much light it stops: faint ones too
        alpha = np.maximum(alpha, one)
    label = (alpha > 0.15).astype(np.float32) - ((alpha > 0.03) & (alpha <= 0.15)).astype(np.float32)
    if n == 0:
        return img, label
    soft = blur(alpha, rng.uniform(0.3, 1.0))   # the scanner's own blur
    # Light as on a negative's positive: toward white, often tinted (fibres and specks of dye: pink, cyan...).
    r = rng.random()
    spread = 0.08 if r < 0.4 else 0.35 if r < 0.75 else 0.5
    tint = (np.ones(3) - rng.uniform(0, spread, 3)).astype(np.float32)
    tint /= tint.max()
    top = np.minimum(1, np.maximum(img.max(), 0.85) * tint)
    out = img * (1 - soft[..., None]) + top * soft[..., None]
    out += (rng.normal(0, rng.uniform(0.005, 0.03), out.shape) * soft[..., None]).astype(np.float32)
    return np.clip(out, 0, 1).astype(np.float32), label


def augment(img):
    # Exposure and colour of other films: gain per channel and a gamma. (Flips and turns are done with the mask.)
    img = np.clip(img * rng.uniform(0.75, 1.25, 3).astype(np.float32), 0, 1) ** rng.uniform(0.8, 1.25)
    return np.ascontiguousarray(img, dtype=np.float32)


def batch(images, ignores, size):
    xs, ys, ws = [], [], []
    for _ in range(size):
        k = rng.integers(len(images))
        img, ign = images[k], ignores[k]
        h, w, _ = img.shape
        y0, x0 = rng.integers(0, h - PATCH), rng.integers(0, w - PATCH)
        patch = img[y0:y0 + PATCH, x0:x0 + PATCH]
        keep = ~ign[y0:y0 + PATCH, x0:x0 + PATCH]
        seed = rng.integers(1 << 30)
        local = np.random.default_rng(seed)
        # The same flips for patch and ignore mask.
        flips = (local.random() < 0.5, local.random() < 0.5, local.integers(4))
        def geo(a):
            if flips[0]: a = a[:, ::-1]
            if flips[1]: a = a[::-1]
            return np.ascontiguousarray(np.rot90(a, flips[2]))
        patch, keep = geo(patch), geo(keep)
        patch = augment(patch)
        patch, label = defects(patch)
        weight = np.where(label > 0, 1.0, np.where(label < 0, 0.0, keep.astype(np.float32)))   # a painted defect counts even on a suspect
        label = np.maximum(label, 0)
        xs.append(patch.transpose(2, 0, 1))
        ys.append(label[None])
        ws.append(weight[None])
    return (torch.from_numpy(np.stack(xs)), torch.from_numpy(np.stack(ys)), torch.from_numpy(np.stack(ws).astype(np.float32)))


# ---- Network ----

def block(i, o):
    return nn.Sequential(nn.Conv2d(i, o, 3, padding=1), nn.ReLU(inplace=True), nn.Conv2d(o, o, 3, padding=1), nn.ReLU(inplace=True))


class DustNet(nn.Module):
    def __init__(self):
        super().__init__()
        self.e1, self.e2, self.e3 = block(3, 16), block(16, 32), block(32, 64)
        self.mid = block(64, 64)
        self.u3, self.d3 = nn.ConvTranspose2d(64, 64, 2, 2), block(128, 32)
        self.u2, self.d2 = nn.ConvTranspose2d(32, 32, 2, 2), block(64, 16)
        self.u1, self.d1 = nn.ConvTranspose2d(16, 16, 2, 2), block(32, 16)
        self.out = nn.Conv2d(16, 1, 1)

    def forward(self, x):
        a = self.e1(x)
        b = self.e2(F.max_pool2d(a, 2))
        c = self.e3(F.max_pool2d(b, 2))
        m = self.mid(F.max_pool2d(c, 2))
        c = self.d3(torch.cat((self.u3(m), c), 1))
        b = self.d2(torch.cat((self.u2(c), b), 1))
        a = self.d1(torch.cat((self.u1(b), a), 1))
        return self.out(a)


class Exported(nn.Module):
    def __init__(self, net):
        super().__init__()
        self.net = net

    def forward(self, x):
        return torch.sigmoid(self.net(x))


def main(data, out, steps, start=None):
    torch.set_num_threads(os.cpu_count())
    torch.manual_seed(7)
    files = sorted(glob.glob(os.path.join(data, "*.bgr")))
    held = [f for f in files if any(n in f for n in HELD)]
    train = [f for f in files if f not in held]
    images = [load(f) for f in train]
    ignores = [ignore_mask(i) for i in images]
    for f, i in zip(train, ignores):
        print(f"{os.path.basename(f)}: {i.mean() * 100:.2f} % left out as possible real defects")
    net = DustNet()
    if start:   # go on from weights already trained, with a gentler rate
        net.load_state_dict(torch.load(start, weights_only=True))
    peak = 1e-3 if start else 2e-3
    print(f"parameters: {sum(p.numel() for p in net.parameters())}")
    opt = torch.optim.AdamW(net.parameters(), lr=peak, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, max_lr=peak, total_steps=steps)
    start = time.time()
    for step in range(1, steps + 1):
        x, y, wgt = batch(images, ignores, 16)
        logits = net(x)
        bce = F.binary_cross_entropy_with_logits(logits, y, weight=wgt, pos_weight=torch.tensor(4.0), reduction="sum") / wgt.sum()
        p = torch.sigmoid(logits) * wgt
        dice = 1 - (2 * (p * y).sum() + 1) / (p.sum() + (y * wgt).sum() + 1)
        loss = bce + dice
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if step % 100 == 0:
            with torch.no_grad():
                pred = (p > 0.5).float()
                tp = (pred * y).sum().item()
                prec = tp / max(1, pred.sum().item())
                rec = tp / max(1, (y * wgt).sum().item())
            print(f"step {step}: loss {loss.item():.3f}, precision {prec:.2f}, recall {rec:.2f}, {time.time() - start:.0f} s", flush=True)
    os.makedirs(out, exist_ok=True)
    torch.save(net.state_dict(), os.path.join(data, "dustnet.pt"))
    path = os.path.join(out, "dust-detect.onnx")
    torch.onnx.export(Exported(net.eval()), (torch.rand(1, 3, 64, 64),), path, input_names=["input"], output_names=["output"],
                      dynamic_axes={"input": {2: "h", 3: "w"}, "output": {2: "h", 3: "w"}}, opset_version=17, dynamo=False)
    print(path, os.path.getsize(path))


if __name__ == "__main__":
    steps = int(sys.argv[sys.argv.index("--passi") + 1]) if "--passi" in sys.argv else 3000
    start = sys.argv[sys.argv.index("--da") + 1] if "--da" in sys.argv else None
    main(sys.argv[1], sys.argv[2], steps, start)
