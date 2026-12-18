"""
Trains the colour-cast finder of ScanGearTwo.AI (wb-detect.onnx): a small network, written here, that looks at a
picture and gives the colour of the light it seems to have been taken (or scanned, or faded) under; the app divides
it out. No photos with their casts marked exist, so they are made: photos well balanced by their authors (the
Unsplash Lite pictures of wb_fetch.py / wb_prepare.ps1) are given random casts (gains on the linear channels, up to
about ±50 %), and the network must find each one again.

The network follows FC4 (Hu, Wang, Lin, CVPR 2017) in its idea: every place of the picture gives its own estimate and a
confidence, and the answer is their sum weighted by the confidences, so that a white wall counts more than a red car.
It works on the linear picture divided by its mean, so the exposure does not matter.

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\wb_train.py tools\\ai-data\\wb\\foto-128.bgr OUT_DIR [--passi N]

The last 400 photos stay out of training; wb_train.py measures on them at the end, against grey world and shades of
grey: the angle between the light found and the cast given (0° = exact).
"""
import os
import sys
import time

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

SIZE, CROP, HELD = 128, 112, 400
rng = np.random.default_rng(11)


def to_linear(s):
    return np.where(s <= 0.04045, s / 12.92, ((s + 0.055) / 1.055) ** 2.4).astype(np.float32)


def load(path):
    raw = np.fromfile(path, np.uint8)
    imgs = raw.reshape(-1, SIZE, SIZE, 3)[:, :, :, ::-1]
    return to_linear(imgs / 255.0)


def prepare(x):
    """(N, 3, H, W) linear → divided by each picture's mean, so exposure does not count."""
    return x / (x.mean(dim=(1, 2, 3), keepdim=True) + 1e-4)


class CastNet(nn.Module):
    def __init__(self):
        super().__init__()
        chans = [3, 32, 64, 128, 192]
        layers = []
        for a, b in zip(chans, chans[1:]):
            layers += [nn.Conv2d(a, b, 3, 2, 1), nn.ReLU(), nn.Conv2d(b, b, 3, 1, 1), nn.ReLU()]
        self.body = nn.Sequential(*layers)
        self.head = nn.Conv2d(chans[-1], 4, 1)

    def forward(self, x):
        out = self.head(self.body(prepare(x)))
        rgb = F.softplus(out[:, :3])
        conf = torch.softmax(out[:, 3:].flatten(1), 1).view_as(out[:, 3:])
        light = (rgb * conf).sum(dim=(2, 3))
        return light / light.norm(dim=1, keepdim=True)


def random_cast(n):
    c = np.exp(rng.uniform(-0.4, 0.4, (n, 3))).astype(np.float32)
    return c / c[:, 1:2]


def batch(images, size):
    idx = rng.integers(0, len(images), size)
    y0, x0 = rng.integers(0, SIZE - CROP + 1, 2)
    x = images[idx, y0:y0 + CROP, x0:x0 + CROP].copy()
    if rng.random() < 0.5:
        x = x[:, :, ::-1]
    cast = random_cast(size)
    # Now and then no cast at all: a well-balanced picture must stay as it is.
    cast[rng.random(size) < 0.15] = 1
    x = x * cast[:, None, None, :] * rng.uniform(0.5, 1.5, (size, 1, 1, 1)).astype(np.float32)
    return torch.from_numpy(np.ascontiguousarray(x.transpose(0, 3, 1, 2))), torch.from_numpy(cast)


def angle(a, b):
    a = a / a.norm(dim=1, keepdim=True)
    b = b / b.norm(dim=1, keepdim=True)
    return torch.rad2deg(torch.acos((a * b).sum(1).clamp(-0.999999, 0.999999)))


def evaluate(net, images):
    r = np.random.default_rng(99)
    casts = np.exp(r.uniform(-0.4, 0.4, (len(images), 3))).astype(np.float32)
    x = images * casts[:, None, None, :]
    xt = torch.from_numpy(np.ascontiguousarray(x.transpose(0, 3, 1, 2)))
    ct = torch.from_numpy(casts)
    with torch.no_grad():
        found = {
            "rete": torch.cat([net(xt[i:i + 100]) for i in range(0, len(xt), 100)]),
            "mondo grigio": xt.mean(dim=(2, 3)),
            "sfumature di grigio p6": (xt ** 6).mean(dim=(2, 3)) ** (1 / 6),
        }
    for name, f in found.items():
        e = angle(f, ct).numpy()
        print(f"{name}: errore medio {e.mean():.2f}°, mediano {np.median(e):.2f}°, 90 % entro {np.percentile(e, 90):.2f}°")


def main(data, out, steps):
    torch.set_num_threads(os.cpu_count())
    torch.manual_seed(3)
    images = load(data)
    train, held = images[:-HELD], images[-HELD:]
    print(f"{len(train)} foto per l'addestramento, {len(held)} per la prova")
    net = CastNet()
    print(f"parametri: {sum(p.numel() for p in net.parameters())}")
    opt = torch.optim.AdamW(net.parameters(), lr=2e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, max_lr=2e-3, total_steps=steps)
    start = time.time()
    for step in range(1, steps + 1):
        x, cast = batch(train, 32)
        loss = angle(net(x), cast).mean()
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        if step % 200 == 0:
            print(f"passo {step}: errore {loss.item():.2f}°, {time.time() - start:.0f} s", flush=True)
    net.eval()
    evaluate(net, held)
    os.makedirs(out, exist_ok=True)
    torch.save(net.state_dict(), os.path.join(out, "castnet.pt"))
    path = os.path.join(out, "wb-detect.onnx")
    torch.onnx.export(net, (torch.rand(1, 3, 128, 128),), path, input_names=["input"], output_names=["output"],
                      dynamic_axes={"input": {2: "h", 3: "w"}}, opset_version=17, dynamo=False)
    print(path, os.path.getsize(path))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], int(sys.argv[sys.argv.index("--passi") + 1]) if "--passi" in sys.argv else 6000)
