"""
Turns DDColor "paper tiny" (Apache-2.0, Xiaoyang Kang et al., ICCV 2023) into the ONNX file ScanGearTwo.AI loads for
colouring black and white pictures, and for finding a colour cast (ColorModel).

    tools\\ai-venv\\Scripts\\python.exe -I tools\\ai\\convert_ddcolor.py tools\\ai-weights\\ddcolor-tiny src\\ScanGearTwo.AI\\Models

The network is written out here with the layer names of the published weights:
- encoder: ConvNeXt-T (depths 3-3-9-3, widths 96-192-384-768); the four stages are read after a LayerNorm each;
- pixel decoder: three U-Net steps (pixel shuffle ×2 with a blur, the skip through a BatchNorm, a 3×3 conv) and a last
  pixel shuffle ×4, back to the full 512 × 512;
- colour decoder: 100 queries through 9 transformer layers (cross-attention to the three scales in turn, self-attention,
  feed-forward), each turned into a 256-wide colour embedding; their products with the full-size features are 100
  maps, which a 1×1 conv (with the grey input) turns into a and b of CIE Lab.
Spectral norm is folded into the weights: at inference it only divides each weight by u·Wv, with the u and v saved.

Input: (1, 3, 512, 512), the picture in grey (R = G = B, the sRGB of its lightness), 0–1. Output: (1, 2, 512, 512), a
and b as OpenCV's float Lab has them (about −128 to 127). Weights are loaded with weights_only=True.
"""
import math
import os
import sys

import torch
import torch.nn as nn
import torch.nn.functional as F


class ChannelsFirstNorm(nn.Module):
    def __init__(self, dim):
        super().__init__()
        self.weight = nn.Parameter(torch.ones(dim))
        self.bias = nn.Parameter(torch.zeros(dim))

    def forward(self, x):
        u = x.mean(1, keepdim=True)
        s = (x - u).pow(2).mean(1, keepdim=True)
        return self.weight[:, None, None] * (x - u) / torch.sqrt(s + 1e-6) + self.bias[:, None, None]


class Block(nn.Module):
    def __init__(self, dim):
        super().__init__()
        self.dwconv = nn.Conv2d(dim, dim, 7, padding=3, groups=dim)
        self.norm = nn.LayerNorm(dim, eps=1e-6)
        self.pwconv1 = nn.Linear(dim, 4 * dim)
        self.pwconv2 = nn.Linear(4 * dim, dim)
        self.gamma = nn.Parameter(torch.ones(dim))

    def forward(self, x):
        y = self.dwconv(x).permute(0, 2, 3, 1)
        y = self.gamma * self.pwconv2(F.gelu(self.pwconv1(self.norm(y))))
        return x + y.permute(0, 3, 1, 2)


class ConvNeXt(nn.Module):
    def __init__(self, depths=(3, 3, 9, 3), dims=(96, 192, 384, 768)):
        super().__init__()
        self.downsample_layers = nn.ModuleList([nn.Sequential(nn.Conv2d(3, dims[0], 4, 4), ChannelsFirstNorm(dims[0]))])
        for i in range(3):
            self.downsample_layers.append(nn.Sequential(ChannelsFirstNorm(dims[i]), nn.Conv2d(dims[i], dims[i + 1], 2, 2)))
        self.stages = nn.ModuleList([nn.Sequential(*[Block(dims[i]) for _ in range(depths[i])]) for i in range(4)])
        for i in range(4):
            self.add_module(f"norm{i}", ChannelsFirstNorm(dims[i]))
        self.norm = nn.LayerNorm(dims[-1], eps=1e-6)   # the classifier's, unused

    def forward(self, x):
        out = []
        for i in range(4):
            x = self.stages[i](self.downsample_layers[i](x))
            out.append(getattr(self, f"norm{i}")(x))
        return out


class Encoder(nn.Module):
    def __init__(self):
        super().__init__()
        self.arch = ConvNeXt()


class Shuffle(nn.Module):
    """1×1 conv to scale² as many channels, ReLU, pixel shuffle and a 2×2 blur (padded on the top and left)."""

    def __init__(self, ni, nf, scale=2, bn=True):
        super().__init__()
        conv = [nn.Conv2d(ni, nf * scale * scale, 1, bias=not bn)]
        if bn:
            conv.append(nn.BatchNorm2d(nf * scale * scale))
        self.conv = nn.Sequential(*conv)
        self.scale = scale

    def forward(self, x):
        x = F.pixel_shuffle(F.relu(self.conv(x)), self.scale)
        return F.avg_pool2d(F.pad(x, (1, 0, 1, 0), mode="replicate"), 2, stride=1)


class UnetStep(nn.Module):
    def __init__(self, up_in, skip_in, out):
        super().__init__()
        self.shuf = Shuffle(up_in, out)
        self.bn = nn.BatchNorm2d(skip_in)
        self.conv = nn.Sequential(nn.Conv2d(out + skip_in, out, 3, padding=1, bias=False), nn.ReLU(), nn.BatchNorm2d(out))

    def forward(self, up, skip):
        return self.conv(F.relu(torch.cat([self.shuf(up), self.bn(skip)], 1)))


class CrossAttention(nn.Module):
    def __init__(self, d=256, heads=8):
        super().__init__()
        self.multihead_attn = nn.MultiheadAttention(d, heads)
        self.norm = nn.LayerNorm(d)

    def forward(self, tgt, memory, pos, query_pos):
        return self.norm(tgt + self.multihead_attn(tgt + query_pos, memory + pos, memory)[0])


class SelfAttention(nn.Module):
    def __init__(self, d=256, heads=8):
        super().__init__()
        self.self_attn = nn.MultiheadAttention(d, heads)
        self.norm = nn.LayerNorm(d)

    def forward(self, tgt, query_pos):
        q = tgt + query_pos
        return self.norm(tgt + self.self_attn(q, q, tgt)[0])


class FeedForward(nn.Module):
    def __init__(self, d=256, hidden=2048):
        super().__init__()
        self.linear1 = nn.Linear(d, hidden)
        self.linear2 = nn.Linear(hidden, d)
        self.norm = nn.LayerNorm(d)

    def forward(self, x):
        return self.norm(x + self.linear2(F.relu(self.linear1(x))))


class Mlp(nn.Module):
    def __init__(self, d=256, layers=3):
        super().__init__()
        self.layers = nn.ModuleList([nn.Linear(d, d) for _ in range(layers)])

    def forward(self, x):
        for i, layer in enumerate(self.layers):
            x = layer(x)
            if i < len(self.layers) - 1:
                x = F.relu(x)
        return x


def sine_position(h, w, feats=128):
    """DETR's normalised sine position code for an h × w map, as (h·w, 1, 2·feats)."""
    y = torch.arange(1, h + 1, dtype=torch.float32)[:, None].expand(h, w) / (h + 1e-6) * 2 * math.pi
    x = torch.arange(1, w + 1, dtype=torch.float32)[None, :].expand(h, w) / (w + 1e-6) * 2 * math.pi
    dim_t = 10000 ** (2 * (torch.arange(feats, dtype=torch.float32) // 2) / feats)
    px, py = x[..., None] / dim_t, y[..., None] / dim_t
    px = torch.stack((px[..., 0::2].sin(), px[..., 1::2].cos()), 3).flatten(2)
    py = torch.stack((py[..., 0::2].sin(), py[..., 1::2].cos()), 3).flatten(2)
    return torch.cat((py, px), 2).reshape(h * w, 1, 2 * feats)


class ColorDecoder(nn.Module):
    def __init__(self, in_channels=(512, 512, 256), d=256, queries=100, layers=9):
        super().__init__()
        self.query_feat = nn.Embedding(queries, d)
        self.query_embed = nn.Embedding(queries, d)
        self.level_embed = nn.Embedding(len(in_channels), d)
        self.input_proj = nn.ModuleList([nn.Conv2d(c, d, 1) for c in in_channels])
        self.transformer_self_attention_layers = nn.ModuleList([SelfAttention(d) for _ in range(layers)])
        self.transformer_cross_attention_layers = nn.ModuleList([CrossAttention(d) for _ in range(layers)])
        self.transformer_ffn_layers = nn.ModuleList([FeedForward(d) for _ in range(layers)])
        self.decoder_norm = nn.LayerNorm(d)
        self.color_embed = Mlp(d)

    def forward(self, scales, features):
        src, pos = [], []
        for i, f in enumerate(scales):
            pos.append(sine_position(f.shape[2], f.shape[3]))
            src.append((self.input_proj[i](f).flatten(2) + self.level_embed.weight[i][None, :, None]).permute(2, 0, 1))
        query_pos = self.query_embed.weight.unsqueeze(1)
        out = self.query_feat.weight.unsqueeze(1)
        for i in range(len(self.transformer_ffn_layers)):
            k = i % len(scales)
            out = self.transformer_cross_attention_layers[i](out, src[k], pos[k], query_pos)
            out = self.transformer_self_attention_layers[i](out, query_pos)
            out = self.transformer_ffn_layers[i](out)
        embed = self.color_embed(self.decoder_norm(out).transpose(0, 1))
        return torch.einsum("bqc,bchw->bqhw", embed, features)


class Decoder(nn.Module):
    def __init__(self):
        super().__init__()
        self.layers = nn.ModuleList([UnetStep(768, 384, 512), UnetStep(512, 192, 512), UnetStep(512, 96, 256)])
        self.last_shuf = Shuffle(256, 256, scale=4, bn=False)
        self.color_decoder = ColorDecoder()

    def forward(self, stages):
        out0 = self.layers[0](stages[3], stages[2])
        out1 = self.layers[1](out0, stages[1])
        out2 = self.layers[2](out1, stages[0])
        return self.color_decoder([out0, out1, out2], self.last_shuf(out2))


class DDColor(nn.Module):
    def __init__(self):
        super().__init__()
        self.encoder = Encoder()
        self.decoder = Decoder()
        self.refine_net = nn.Sequential(nn.Sequential(nn.Conv2d(100 + 3, 2, 1)))
        self.register_buffer("mean", torch.tensor([0.485, 0.456, 0.406]).view(1, 3, 1, 1))
        self.register_buffer("std", torch.tensor([0.229, 0.224, 0.225]).view(1, 3, 1, 1))

    def forward(self, x):
        x = (x - self.mean) / self.std
        features = self.decoder(self.encoder.arch(x))
        return self.refine_net(torch.cat([features, x], 1))


def fold_spectral(state):
    """weight_orig / (u · W v) for every spectral-normed weight, as torch does it in eval mode."""
    out = {}
    for k, v in state.items():
        if k.endswith("weight_u") or k.endswith("weight_v"):
            continue
        if k.endswith("weight_orig"):
            p = k[:-len("weight_orig")]
            u, w_v = state[p + "weight_u"], state[p + "weight_v"]
            sigma = torch.dot(u, v.reshape(v.shape[0], -1) @ w_v)
            out[p + "weight"] = v / sigma
        else:
            out[k] = v
    return out


def main(weights, out):
    torch.set_num_threads(os.cpu_count())
    state = torch.load(os.path.join(weights, "pytorch_model.bin"), map_location="cpu", weights_only=True)
    net = DDColor()
    net.load_state_dict(fold_spectral(state), strict=True)
    net.eval()
    os.makedirs(out, exist_ok=True)
    path = os.path.join(out, "ddcolor-tiny.onnx")
    with torch.no_grad():
        torch.onnx.export(net, (torch.rand(1, 3, 512, 512),), path, input_names=["input"], output_names=["output"],
                          opset_version=17, dynamo=False)
    print(path, os.path.getsize(path))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
