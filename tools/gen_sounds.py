#!/usr/bin/env python3
"""生成 VTR 内置无线电提示音。无外部依赖，只用 stdlib。

短、干净、有对讲机味：快起包络 + 轻微谐波 + 尾部降噪。
"""
import math
import os
import random
import struct
import wave

SR = 44100
OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                   "src", "VTR", "Resources", "sounds")


def envelope(n, attack_s=0.005, release_s=None):
    attack = max(1, int(attack_s * SR))
    release = max(1, int((release_s if release_s is not None else max(0.06, n / SR * 0.6)) * SR))
    env = [1.0] * n
    for i in range(min(attack, n)):
        env[i] = i / attack
    for i in range(min(release, n)):
        env[n - 1 - i] = (i / release) ** 1.6
    return env


def tone(freq, dur_s, harmonics=(1.0, 0.25, 0.1)):
    n = int(dur_s * SR)
    total = sum(harmonics)
    out = []
    for i in range(n):
        t = i / SR
        v = sum(h * math.sin(2 * math.pi * freq * (k + 1) * t) for k, h in enumerate(harmonics))
        out.append(v / total)
    return out


def silence(dur_s):
    return [0.0] * int(dur_s * SR)


def mix(a, b, gain_b=1.0):
    n = max(len(a), len(b))
    a = a + [0.0] * (n - len(a))
    b = b + [0.0] * (n - len(b))
    return [x + gain_b * y for x, y in zip(a, b)]


def apply_env(sig, attack_s, release_s=None):
    env = envelope(len(sig), attack_s, release_s)
    return [x * e for x, e in zip(sig, env)]


def radio_floor(n, amp=0.012, seed=7):
    rng = random.Random(seed)
    return [rng.gauss(0, amp) for _ in range(n)]


def save(name, sig):
    path = os.path.join(OUT, name)
    peak = max(1e-9, max(abs(x) for x in sig))
    scale = 0.9 / peak if peak > 0.9 else 1.0
    frames = bytearray()
    for x in sig:
        v = max(-1.0, min(1.0, x * scale))
        frames += struct.pack("<h", int(v * 32767))
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(bytes(frames))
    return path, len(sig) / SR


def main():
    os.makedirs(OUT, exist_ok=True)
    results = []

    # ding —— 清脆双音，进入频道
    n = int(0.22 * SR)
    ding = mix(apply_env(tone(1180, 0.22), 0.004, 0.16),
               apply_env(tone(2360, 0.22), 0.004, 0.14), 0.22)
    results.append(save("ding.wav", ding))

    # pop —— 短促闷响，切走
    pop = []
    for i in range(int(0.11 * SR)):
        t = i / SR
        f = 420 * math.exp(-9 * t)
        pop.append(math.sin(2 * math.pi * f * t) * math.exp(-26 * t) * 0.9)
    results.append(save("pop.wav", pop))

    # buzz —— 低频嗡，拒绝/错误
    buzz = []
    for i in range(int(0.16 * SR)):
        t = i / SR
        v = 0.6 * math.sin(2 * math.pi * 220 * t) + 0.4 * math.sin(2 * math.pi * 233 * t)
        buzz.append(math.tanh(v * 2.2))
    results.append(save("buzz.wav", apply_env(buzz, 0.006, 0.10)))

    # click —— 对讲机按键脆响
    rng = random.Random(11)
    click = []
    for i in range(int(0.045 * SR)):
        t = i / SR
        hit = rng.gauss(0, 0.7) * math.exp(-70 * t)
        body = 0.4 * math.sin(2 * math.pi * 1800 * t) * math.exp(-60 * t)
        click.append(max(-1.0, min(1.0, hit + body)))
    results.append(save("click.wav", click))

    # radio —— 双音 + 底噪，最有战术感
    seg1 = apply_env(tone(900, 0.13), 0.004, 0.05)
    seg2 = apply_env(tone(1350, 0.10), 0.004, 0.06)
    radio = seg1 + silence(0.03) + seg2
    radio = [x + n for x, n in zip(radio, radio_floor(len(radio)))]
    fade = int(0.02 * SR)
    for i in range(min(fade, len(radio))):
        radio[i] *= i / fade
    results.append(save("radio.wav", radio))

    for path, dur in results:
        print(f"{os.path.basename(path):<12} {dur*1000:6.0f} ms  {os.path.getsize(path):>7} bytes")


if __name__ == "__main__":
    main()
