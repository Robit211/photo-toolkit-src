# 图标（SD 生成版）

生成方式：本地 Forge + `animagineXLV31_v31.safetensors`（Animagine XL 3.1，二次元 SDXL）。

## 参数

| 项 | 值 |
| --- | --- |
| 尺寸 | 768×768（1024 在 8 GB 显存上会 OOM） |
| 采样 | Euler a / 24 步 / CFG 5.5 / CLIP skip 2 |

## 提示词（少女版，当前使用）

```
masterpiece, best quality, very aesthetic, absurdres, app icon, sticker, chibi, 1girl,
holding camera, big sparkling eyes, gentle smile, pastel pink hair, white background,
simple background, flat color, thick outlines, centered composition, cute
```

负面：

```
worst quality, low quality, normal quality, lowres, jpeg artifacts, bad anatomy, bad hands,
bad proportions, missing fingers, extra digits, fewer digits, text, watermark, signature,
username, blurry, photo, realistic, 3d, frame, border, multiple views, nsfw
```

## 备选（相机精灵版）

```
masterpiece, best quality, very aesthetic, absurdres, app icon, chibi, cute camera mascot,
cute face, big sparkling eyes, blush, kawaii, pastel colors, pink and lavender gradient background,
rounded square, flat color, thick outlines, centered composition, simple background, glossy, soft lighting
```

## 由 PNG 生成多尺寸 ico

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\make-ico.ps1 `
  -ImagePath .\docs\images\icon-source-girl.png `
  -OutIco .\src\PhotoManager.Wpf\app.ico `
  -OutPng .\docs\images\icon.png
```

脚本会居中裁切为正方形、套 22% 圆角蒙版，输出 16/24/32/48/64/128/256 多尺寸 ico。