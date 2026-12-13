# 2026-12-12: GIF -> анимированный WebP без потерь; проверка: все кадры совпадают попиксельно, длительности те же.
import sys, os, glob
from PIL import Image, ImageChops
root = sys.argv[1]
tot_a = tot_b = 0
for p in sorted(glob.glob(os.path.join(root, '**', '*.gif'), recursive=True)):
    im = Image.open(p); fr = []; d = []
    for i in range(im.n_frames):
        im.seek(i); fr.append(im.convert('RGB')); d.append(im.info.get('duration', 100))
    loop = im.info.get('loop', 0)
    dst = p[:-4] + '.webp'
    fr[0].save(dst, save_all=True, append_images=fr[1:], duration=d, loop=loop, lossless=True, quality=100, method=6, allow_mixed=False)
    w = Image.open(dst)
    assert w.n_frames == len(fr), (p, w.n_frames, len(fr))
    for i in range(w.n_frames):
        w.seek(i)
        diff = ImageChops.difference(w.convert('RGB'), fr[i]).getbbox()
        assert diff is None, (p, i, diff)
        assert abs(w.info.get('duration', 0) - d[i]) <= 1, (p, i, w.info.get('duration'), d[i])
    w.close(); im.close()
    a, b = os.path.getsize(p), os.path.getsize(dst)
    tot_a += a; tot_b += b
    os.remove(p)
    print(f'{os.path.relpath(p, root)} {a//1024}KB -> {b//1024}KB')
print(f'TOTAL {tot_a/1048576:.2f} MB -> {tot_b/1048576:.2f} MB ({100*(1-tot_b/tot_a):.0f}% меньше)')
