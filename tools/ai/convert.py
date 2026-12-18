"""
Turns the official model weights into the ONNX files ScanGearTwo.AI loads.

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\convert.py tools\\ai-weights src\\ScanGearTwo.AI\\Models

The networks are written out here from their papers' descriptions, with the layer names of the published weights:
- Real-ESRGAN "general v3" (SRVGGNetCompact, BSD-3, Xintao Wang et al.): 32 convolutions at 64 features, ×4. The
  plain model and its "wdn" twin (less denoising) go into one graph, blended by an input as Real-ESRGAN does for its
  denoise strength.
- FFDNet colour (KAIR, MIT, Kai Zhang et al.): the noise level is a second input, so the strength stays adjustable.

Weights are loaded with weights_only=True: a .pth is a pickle, and nothing in it may run.
"""
import os
import sys

import torch
import torch.nn as nn
import torch.nn.functional as F


class SrvggCompact(nn.Module):
    def __init__(self, features=64, convs=32, scale=4):
        super().__init__()
        self.scale = scale
        layers = [nn.Conv2d(3, features, 3, 1, 1), nn.PReLU(features)]
        for _ in range(convs):
            layers += [nn.Conv2d(features, features, 3, 1, 1), nn.PReLU(features)]
        layers.append(nn.Conv2d(features, 3 * scale * scale, 3, 1, 1))
        self.body = nn.ModuleList(layers)

    def forward(self, x):
        out = x
        for layer in self.body:
            out = layer(out)
        out = F.pixel_shuffle(out, self.scale)
        return out + F.interpolate(x, scale_factor=self.scale, mode="nearest")


class BlendedSrvgg(nn.Module):
    """
    The two Real-ESRGAN v3 models in one graph, blended by a second input: denoise (1, 1, 1, 1) from 0 (the "wdn"
    model, keeps grain and fine noise) to 1 (the plain model, smooths them). Real-ESRGAN mixes the weights the same
    way for its denoise strength; here the mix is done per run, on the 1.2 M weights, which costs little against the
    convolutions over a tile.
    """

    def __init__(self, strong, weak):
        super().__init__()
        self.scale = strong.scale
        self.strong = nn.ParameterList([p for p in strong.parameters()])
        self.weak = nn.ParameterList([p for p in weak.parameters()])
        self.kinds = ["prelu" if isinstance(m, nn.PReLU) else "conv" for m in strong.body]

    def forward(self, x, denoise):
        a = denoise.reshape(())
        out = x
        i = 0
        for kind in self.kinds:
            if kind == "conv":
                w = a * self.strong[i] + (1 - a) * self.weak[i]
                b = a * self.strong[i + 1] + (1 - a) * self.weak[i + 1]
                out = F.conv2d(out, w, b, padding=1)
                i += 2
            else:
                out = F.prelu(out, a * self.strong[i] + (1 - a) * self.weak[i])
                i += 1
        out = F.pixel_shuffle(out, self.scale)
        return out + F.interpolate(x, scale_factor=self.scale, mode="nearest")


class Ffdnet(nn.Module):
    """Input: image (N, 3, H, W) with H and W even, and sigma (N, 1, 1, 1) = noise level / 255."""

    def __init__(self, features=96, blocks=12):
        super().__init__()
        layers = [nn.Identity(), nn.Conv2d(3 * 4 + 1, features, 3, 1, 1), nn.ReLU()]
        for _ in range(blocks - 2):
            layers += [nn.Conv2d(features, features, 3, 1, 1), nn.ReLU()]
        layers += [nn.Conv2d(features, 3 * 4, 3, 1, 1), nn.Identity()]
        self.model = nn.Sequential(*layers)

    def forward(self, x, sigma):
        x = F.pixel_unshuffle(x, 2)
        m = sigma.expand(-1, -1, x.shape[2], x.shape[3])
        x = self.model(torch.cat((x, m), 1))
        return F.pixel_shuffle(x, 2)


def load(path, net):
    state = torch.load(path, map_location="cpu", weights_only=True)
    for key in ("params_ema", "params"):
        if isinstance(state, dict) and key in state:
            state = state[key]
            break
    mine = net.state_dict()
    if list(state) != list(mine):
        # KAIR's Sequential numbers the layers its own way: match them in order, shapes must agree.
        if len(state) != len(mine):
            raise SystemExit(f"{path}: {len(state)} tensors, the network has {len(mine)}")
        state = dict(zip(mine, state.values()))
    net.load_state_dict(state, strict=True)
    return net.eval()


def export(net, inputs, names, path):
    dynamic = {n: {2: "h", 3: "w"} for n in names[:1]}
    dynamic["output"] = {2: "oh", 3: "ow"}
    torch.onnx.export(net, inputs, path, input_names=names, output_names=["output"], dynamic_axes=dynamic,
                      opset_version=17, dynamo=False)
    print(path, os.path.getsize(path))


def main(weights, out):
    os.makedirs(out, exist_ok=True)
    with torch.no_grad():
        strong = load(os.path.join(weights, "realesr", "realesr-general-x4v3.pth"), SrvggCompact())
        weak = load(os.path.join(weights, "realesr", "realesr-general-wdn-x4v3.pth"), SrvggCompact())
        net = BlendedSrvgg(strong, weak).eval()
        x = torch.rand(1, 3, 48, 40)
        for a in (0.0, 1.0):   # the blend at its ends is each model as published
            ref = strong(x) if a else weak(x)
            got = net(x, torch.full((1, 1, 1, 1), a))
            print(f"blend {a}: max difference {float((ref - got).abs().max()):.2e}")
        export(net, (torch.rand(1, 3, 64, 64), torch.full((1, 1, 1, 1), 0.5)), ["input", "denoise"],
               os.path.join(out, "realesr-general-x4v3.onnx"))
        net = load(os.path.join(weights, "ffdnet", "ffdnet_color.pth"), Ffdnet())
        export(net, (torch.rand(1, 3, 64, 64), torch.full((1, 1, 1, 1), 15 / 255)), ["input", "sigma"],
               os.path.join(out, "ffdnet-color.onnx"))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
