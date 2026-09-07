from __future__ import annotations

import re
from pathlib import Path

from docx import Document
from docx.enum.section import WD_SECTION
from docx.enum.table import WD_ALIGN_VERTICAL, WD_TABLE_ALIGNMENT
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from docx.shared import Cm, Inches, Pt, RGBColor
from PIL import Image, ImageDraw, ImageFont


OUTPUT = Path(__file__).with_name("CANDataAnalyse 用户操作说明书.docx")
FALLBACK_OUTPUT = Path(__file__).with_name("CANDataAnalyse 用户操作说明书-修订版.docx")
IMAGE_DIR = Path(__file__).with_name("images")
FONT_NAME = "Microsoft YaHei"

ACCENT = RGBColor(31, 77, 120)
HEADING = RGBColor(46, 116, 181)
MUTED = RGBColor(91, 112, 135)
LIGHT_BLUE = "E8EEF5"
LIGHT_GRAY = "F4F6F9"
BORDER = "B7C7D9"
MANUAL_IMAGES: dict[str, Path] = {}
HEADING_COUNTERS = {1: 0, 2: 0, 3: 0}
CURRENT_CHAPTER = 0
FIGURE_COUNTERS: dict[int, int] = {}
TABLE_COUNTERS: dict[int, int] = {}


def font(size: int, bold: bool = False) -> ImageFont.FreeTypeFont:
    candidates = [
        r"C:\Windows\Fonts\msyhbd.ttc" if bold else r"C:\Windows\Fonts\msyh.ttc",
        r"C:\Windows\Fonts\simhei.ttf",
        r"C:\Windows\Fonts\simsun.ttc",
    ]
    for candidate in candidates:
        if Path(candidate).exists():
            return ImageFont.truetype(candidate, size)
    return ImageFont.load_default()


def draw_round(
    draw: ImageDraw.ImageDraw,
    xy: tuple[int, int, int, int],
    fill: str,
    outline: str = "#B7C7D9",
    radius: int = 16,
    width: int = 2,
) -> None:
    draw.rounded_rectangle(xy, radius=radius, fill=fill, outline=outline, width=width)


def draw_text(
    draw: ImageDraw.ImageDraw,
    xy: tuple[int, int],
    text: str,
    size: int = 24,
    fill: str = "#0B2545",
    bold: bool = False,
    anchor: str | None = None,
) -> None:
    draw.text(xy, text, font=font(size, bold), fill=fill, anchor=anchor)


def draw_wrapped_text(
    draw: ImageDraw.ImageDraw,
    xy: tuple[int, int],
    text: str,
    max_width: int,
    size: int = 22,
    fill: str = "#0B2545",
    bold: bool = False,
    line_gap: int = 8,
) -> None:
    current = ""
    lines: list[str] = []
    fnt = font(size, bold)
    for ch in text:
        test = current + ch
        if draw.textlength(test, font=fnt) <= max_width:
            current = test
        else:
            if current:
                lines.append(current)
            current = ch
    if current:
        lines.append(current)
    x, y = xy
    for line in lines:
        draw.text((x, y), line, font=fnt, fill=fill)
        y += size + line_gap


def marker(
    draw: ImageDraw.ImageDraw,
    center: tuple[int, int],
    number: int,
    color: str = "#2563EB",
) -> None:
    x, y = center
    draw.ellipse((x - 18, y - 18, x + 18, y + 18), fill=color, outline="white", width=3)
    draw.text((x, y + 1), str(number), font=font(20, True), fill="white", anchor="mm")


def arrow(
    draw: ImageDraw.ImageDraw,
    start: tuple[int, int],
    end: tuple[int, int],
    color: str = "#E4572E",
    width: int = 4,
) -> None:
    draw.line((start, end), fill=color, width=width)
    ex, ey = end
    sx, sy = start
    dx = ex - sx
    dy = ey - sy
    length = max((dx * dx + dy * dy) ** 0.5, 1)
    ux, uy = dx / length, dy / length
    px, py = -uy, ux
    size = 14
    points = [
        (ex, ey),
        (ex - ux * size + px * size * 0.55, ey - uy * size + py * size * 0.55),
        (ex - ux * size - px * size * 0.55, ey - uy * size - py * size * 0.55),
    ]
    draw.polygon(points, fill=color)


def base_canvas(title: str) -> tuple[Image.Image, ImageDraw.ImageDraw]:
    img = Image.new("RGB", (1600, 900), "#FFFFFF")
    draw = ImageDraw.Draw(img)
    draw.rectangle((0, 0, 1600, 76), fill="#E8F0F8")
    draw_text(draw, (34, 23), title, 30, "#0B2545", True)
    return img, draw


def save_image(img: Image.Image, name: str) -> Path:
    IMAGE_DIR.mkdir(parents=True, exist_ok=True)
    path = IMAGE_DIR / name
    img.save(path, "PNG")
    return path


def generate_manual_images() -> dict[str, Path]:
    images: dict[str, Path] = {}

    img, draw = base_canvas("CANDataAnalyse 主界面布局")
    draw_round(draw, (25, 95, 1575, 160), "#F8FAFD")
    toolbar = ["打开 DBC", "打开日志", "CSV 模板", "生成曲线", "导出 PNG", "导出 Excel", "实时跟随", "语言"]
    x = 45
    for text in toolbar:
        draw_round(draw, (x, 108, x + 165, 148), "#FFFFFF", "#9DB7D6", 10)
        draw_text(draw, (x + 82, 129), text, 20, "#0B2545", True, "mm")
        x += 185
    marker(draw, (35, 100), 1)
    draw_text(draw, (55, 74), "① 顶部工具栏：文件导入、曲线生成、导出、实时跟随和语言切换", 20, "#5B7087")

    draw_round(draw, (25, 185, 355, 760), "#F8FAFD")
    draw_text(draw, (45, 210), "信号选择区", 26, "#0B2545", True)
    for i, text in enumerate(["0x1801FFF4  b2a_sum_info1", "  ☑ soc  pct", "  ☑ pack_inner_volt  V", "  ☐ current  A", "0x1802FFF4  b2a_sum_info2"]):
        draw_text(draw, (45, 270 + i * 45), text, 22)
    marker(draw, (337, 210), 2, "#0EA5A3")
    draw_round(draw, (380, 185, 650, 760), "#FFFFFF")
    draw_text(draw, (405, 210), "图例 / 当前值", 26, "#0B2545", True)
    for i, (name, value, color) in enumerate([("soc", "35.2", "#10A37F"), ("volt", "36.2", "#E07A00"), ("current", "-0.1", "#D92D7E")]):
        y = 280 + i * 90
        draw.ellipse((410, y, 432, y + 22), fill=color)
        draw_text(draw, (445, y - 4), name, 23)
        draw_text(draw, (595, y - 4), value, 25, "#000000", True)
    marker(draw, (632, 210), 3, "#0EA5A3")
    draw_round(draw, (675, 185, 1575, 760), "#FFFFFF")
    draw_text(draw, (700, 210), "曲线分析区", 26, "#0B2545", True)
    for gy in range(290, 725, 70):
        draw.line((710, gy, 1545, gy), fill="#E1EAF3", width=2)
    for gx in range(750, 1545, 100):
        draw.line((gx, 260, gx, 725), fill="#E1EAF3", width=2)
    draw.line([(740, 690), (900, 640), (1060, 545), (1220, 420), (1450, 390)], fill="#2563EB", width=5)
    draw.line([(740, 610), (930, 600), (1080, 590), (1300, 580), (1450, 570)], fill="#10A37F", width=5)
    marker(draw, (1500, 210), 4, "#0EA5A3")
    draw_round(draw, (25, 790, 1575, 865), "#F8FAFD")
    draw_text(draw, (50, 815), "DBC: temp.dbc    日志: temp.asc    模板: 不适用", 22, "#0B2545")
    draw_text(draw, (50, 845), "数据帧 4,230,877    错误行 0    未知 ID 1,338,247    实时跟随：未启动", 20, "#5B7087")
    draw_round(draw, (1260, 820, 1545, 845), "#22C55E", "#22C55E", 8)
    marker(draw, (1500, 795), 5, "#0EA5A3")
    images["main"] = save_image(img, "01-main-workspace.png")

    img, draw = base_canvas("CSV 模板匹配与编辑流程")
    steps = [
        ("打开 CSV", "选择日志文件"),
        ("自动匹配", "扫描模板库"),
        ("匹配通过", "可直接生成曲线"),
        ("匹配失败", "查看匹配详情"),
        ("编辑模板", "修正字段映射"),
        ("保存模板", "写入应用根目录"),
    ]
    x = 80
    for idx, (name, desc) in enumerate(steps, 1):
        draw_round(draw, (x, 210, x + 190, 330), "#F8FAFD", "#9DB7D6")
        marker(draw, (x + 20, 210), idx)
        draw_text(draw, (x + 95, 248), name, 24, "#0B2545", True, "mm")
        draw_text(draw, (x + 95, 290), desc, 19, "#5B7087", False, "mm")
        if idx < len(steps):
            arrow(draw, (x + 200, 270), (x + 260, 270), "#2E74B5")
        x += 245
    draw_round(draw, (120, 460, 1480, 760), "#FFFFFF", "#C8D6E5")
    draw_text(draw, (155, 495), "匹配详情应包含：模板名称、结构预检、字段名称、原始值、出现次数和错误说明。", 27, "#0B2545", True)
    details = [
        ("字段", "原始值", "次数", "处理建议"),
        ("帧格式", "Ext", "3481", "映射为扩展帧"),
        ("方向", "Receive", "3481", "映射为 Rx"),
        ("Data", "11223344", "12", "选择无空格单列 Data"),
    ]
    y = 555
    for row_idx, row in enumerate(details):
        x = 160
        for col_idx, text in enumerate(row):
            fill = "#E8EEF5" if row_idx == 0 else "#F8FAFD"
            draw_round(draw, (x, y, x + 300, y + 48), fill, "#C8D6E5", 8)
            draw_text(draw, (x + 150, y + 25), text, 18, "#0B2545", row_idx == 0, "mm")
            x += 300
        y += 55
    images["csv"] = save_image(img, "02-csv-template-flow.png")

    img, draw = base_canvas("CSV 模板编辑器界面结构")
    draw_round(draw, (55, 115, 1545, 180), "#F8FAFD")
    draw_text(draw, (80, 140), "模板名称：temp2    编码：UTF-8    分隔符：逗号", 24, "#0B2545", True)
    marker(draw, (55, 115), 1)

    draw_round(draw, (55, 215, 525, 445), "#FFFFFF", "#C8D6E5")
    marker(draw, (55, 215), 2)
    draw_text(draw, (90, 245), "字段映射", 25, "#0B2545", True)
    mapping_rows = [("时间", "Time"), ("ID", "CanId"), ("DLC", "Length"), ("Data", "DataBytes")]
    for row_idx, (name, value) in enumerate(mapping_rows):
        y = 290 + row_idx * 35
        draw_text(draw, (95, y), name, 18, "#5B7087")
        draw_round(draw, (210, y - 8, 480, y + 22), "#F8FAFD", "#C8D6E5", 8)
        draw_text(draw, (225, y - 2), value, 17, "#0B2545")

    draw_round(draw, (555, 215, 1075, 445), "#FFFFFF", "#C8D6E5")
    marker(draw, (555, 215), 3)
    draw_text(draw, (590, 245), "格式设置", 25, "#0B2545", True)
    settings = [("时间类型", "数值秒 / 文本时间"), ("ID 进制", "十六进制 / 十进制"), ("Data 结构", "单列 / 多列 / 无空格")]
    for row_idx, (name, value) in enumerate(settings):
        y = 300 + row_idx * 45
        draw_text(draw, (595, y), name, 18, "#5B7087")
        draw_round(draw, (735, y - 10, 1030, y + 24), "#F8FAFD", "#C8D6E5", 8)
        draw_text(draw, (750, y - 2), value, 17, "#0B2545")

    draw_round(draw, (1105, 215, 1545, 445), "#FFFFFF", "#C8D6E5")
    marker(draw, (1105, 215), 6)
    draw_text(draw, (1140, 245), "保存 / 测试", 25, "#0B2545", True)
    for idx, label in enumerate(["开始测试", "保存模板", "关闭窗口"]):
        y = 295 + idx * 48
        draw_round(draw, (1160, y, 1465, y + 34), "#EFF6FF", "#9DB7D6", 8)
        draw_text(draw, (1312, y + 18), label, 18, "#0B2545", True, "mm")

    draw_round(draw, (55, 485, 790, 805), "#FFFFFF", "#C8D6E5")
    marker(draw, (55, 485), 4)
    draw_text(draw, (90, 515), "预览区域", 25, "#0B2545", True)
    preview = [
        ("时间", "ID", "DLC", "Data"),
        ("0.000", "0x1801FFF4", "8", "11 22 33 44 ..."),
        ("0.100", "0x1801FFF4", "8", "12 23 34 45 ..."),
        ("0.200", "0x1802FFF4", "8", "21 32 43 54 ..."),
    ]
    y = 565
    for row_idx, row in enumerate(preview):
        x = 95
        for col_idx, text in enumerate(row):
            fill = "#E8EEF5" if row_idx == 0 else "#F8FAFD"
            draw_round(draw, (x, y, x + 160, y + 38), fill, "#C8D6E5", 7)
            draw_text(draw, (x + 80, y + 20), text, 15, "#0B2545", row_idx == 0, "mm")
            x += 160
        y += 45

    draw_round(draw, (820, 485, 1545, 805), "#FFFFFF", "#C8D6E5")
    marker(draw, (820, 485), 5)
    draw_text(draw, (855, 515), "诊断区域", 25, "#0B2545", True)
    diagnostics = [
        ("字段", "原始值", "次数", "说明"),
        ("方向", "Receive", "3481", "映射为 Rx"),
        ("帧格式", "Ext", "3481", "映射为扩展帧"),
        ("Data", "11223344", "12", "选择无空格单列 Data"),
    ]
    y = 565
    for row_idx, row in enumerate(diagnostics):
        x = 860
        for col_idx, text in enumerate(row):
            fill = "#E8EEF5" if row_idx == 0 else "#F8FAFD"
            draw_round(draw, (x, y, x + 155, y + 38), fill, "#C8D6E5", 7)
            draw_text(draw, (x + 78, y + 20), text, 15, "#0B2545", row_idx == 0, "mm")
            x += 155
        y += 45
    images["csv_editor"] = save_image(img, "03-csv-template-editor.png")

    img, draw = base_canvas("曲线分析区界面结构")
    draw_round(draw, (45, 100, 1555, 170), "#F8FAFD")
    draw_text(draw, (75, 125), "单图叠加   每信号子图", 22, "#0B2545", True)
    marker(draw, (55, 100), 1)
    draw_round(draw, (430, 115, 570, 155), "#EFF6FF", "#9DB7D6", 8)
    draw_text(draw, (500, 136), "测量游标", 19, "#0B2545", True, "mm")
    marker(draw, (430, 115), 4, "#0EA5A3")
    draw_text(draw, (660, 125), "单位不一致，请按需显示物理 Y 轴", 19, "#B45309", True)
    marker(draw, (650, 115), 6, "#E07A00")
    for index, label in enumerate(["仅适配 X 轴", "仅适配 Y 轴", "恢复全局"]):
        x0 = 1080 + index * 145
        draw_round(draw, (x0, 115, x0 + 132, 155), "#FFFFFF", "#9DB7D6", 8)
        draw_text(draw, (x0 + 66, 136), label, 17, "#0B2545", True, "mm")
    marker(draw, (1075, 115), 5, "#0EA5A3")

    draw_round(draw, (45, 190, 365, 820), "#F8FAFD")
    draw_text(draw, (75, 220), "图例 / 当前值", 26, "#0B2545", True)
    marker(draw, (350, 200), 2, "#0EA5A3")
    signals = [("soc", "35.2", "#10A37F"), ("volt", "36.2", "#E07A00"), ("current", "-0.1", "#D92D7E")]
    for idx, (name, value, color) in enumerate(signals):
        y = 285 + idx * 145
        draw_round(draw, (75, y, 335, y + 112), "#FFFFFF", "#C8D6E5", 10)
        draw.ellipse((92, y + 25, 112, y + 45), fill=color)
        draw_text(draw, (125, y + 14), name, 20)
        draw_text(draw, (310, y + 14), value, 21, "#000000", True, "ra")
        draw.line((125, y + 72, 185, y + 72), fill=color, width=4 + idx * 2)
        draw_round(draw, (195, y + 54, 270, y + 91), "#EFF6FF", "#9DB7D6", 6)
        draw_text(draw, (232, y + 73), f"线宽 {1.5 + idx * 0.5:g}", 14, "#0B2545", True, "mm")
        draw_round(draw, (280, y + 54, 320, y + 91), "#EFF6FF", "#9DB7D6", 6)
        draw_text(draw, (300, y + 73), "Y", 16, "#2563EB", True, "mm")
    draw_round(draw, (395, 190, 1555, 820), "#FFFFFF")
    marker(draw, (1535, 200), 3, "#0EA5A3")
    for gy in range(260, 780, 75):
        draw.line((440, gy, 1510, gy), fill="#E1EAF3", width=2)
    for gx in range(480, 1510, 125):
        draw.line((gx, 225, gx, 780), fill="#E1EAF3", width=2)
    draw.line([(450, 675), (620, 620), (850, 520), (1070, 430), (1430, 395)], fill="#2563EB", width=6)
    draw.line([(450, 595), (700, 590), (930, 582), (1210, 570), (1430, 565)], fill="#10A37F", width=6)
    draw.line([(450, 720), (650, 720), (650, 665), (830, 665), (830, 730), (1430, 730)], fill="#D92D7E", width=5)
    images["chart"] = save_image(img, "04-chart-analysis.png")

    img, draw = base_canvas("A/B 测量游标")
    draw_text(draw, (800, 125), "A 00:00:12.340    B 00:00:15.875    ΔT 3.535 s", 27, "#0B2545", True, "mm")
    draw_round(draw, (60, 180, 390, 810), "#F8FAFD")
    draw_text(draw, (90, 215), "图例 / 当前值", 26, "#0B2545", True)
    for idx, (name, a_value, b_value, delta, color) in enumerate([
        ("soc", "35.1", "35.4", "+0.3", "#10A37F"),
        ("volt", "36.2", "36.0", "-0.2", "#E07A00"),
        ("current", "-0.1", "0.2", "+0.3", "#D92D7E"),
    ]):
        y = 285 + idx * 145
        draw_round(draw, (90, y, 360, y + 112), "#FFFFFF", "#C8D6E5", 10)
        draw.ellipse((108, y + 22, 128, y + 42), fill=color)
        draw_text(draw, (145, y + 12), name, 20, "#0B2545", True)
        draw_text(draw, (110, y + 62), f"A {a_value}", 17, "#2563EB", True)
        draw_text(draw, (205, y + 62), f"B {b_value}", 17, "#DC2626", True)
        draw_text(draw, (110, y + 89), f"ΔY {delta}", 17, "#0B2545", True)
    draw_round(draw, (420, 180, 1540, 810), "#FFFFFF")
    for gy in range(250, 780, 75):
        draw.line((460, gy, 1500, gy), fill="#E1EAF3", width=2)
    for gx in range(500, 1500, 125):
        draw.line((gx, 220, gx, 780), fill="#E1EAF3", width=2)
    draw.line([(470, 680), (650, 625), (850, 535), (1080, 440), (1450, 400)], fill="#2563EB", width=6)
    draw.line([(470, 605), (720, 600), (960, 590), (1230, 578), (1450, 570)], fill="#10A37F", width=6)
    draw.line((720, 220, 720, 780), fill="#2563EB", width=3)
    draw_round(draw, (685, 185, 755, 230), "#FFFFFF", "#2563EB", 10, 3)
    draw_text(draw, (720, 208), "A", 23, "#2563EB", True, "mm")
    draw.line((1180, 220, 1180, 780), fill="#DC2626", width=3)
    draw_round(draw, (1145, 185, 1215, 230), "#FFFFFF", "#DC2626", 10, 3)
    draw_text(draw, (1180, 208), "B", 23, "#DC2626", True, "mm")
    draw_text(draw, (800, 840), "拖动 A/B 顶部手柄改变时间位置；各曲线吸附到各自最近的真实采样点。", 22, "#5B7087", False, "mm")
    images["measurement"] = save_image(img, "05-measurement-cursors.png")

    img, draw = base_canvas("多 Y 轴与刻度对齐")
    draw_round(draw, (90, 140, 450, 780), "#F8FAFD")
    axis_specs = [("12.5 V", "#E4572E", 220), ("0 A", "#2563EB", 300), ("50 %", "#10A37F", 380)]
    for label, color, x in axis_specs:
        draw.line((x, 190, x, 730), fill=color, width=4)
        draw_text(draw, (x, 170), label, 18, color, True, "mm")
    grid_y = 460
    draw.line((220, grid_y, 1480, grid_y), fill="#64748B", width=4)
    draw_text(draw, (700, grid_y - 38), "对齐网格线：不同单位的指定刻度值位于同一水平位置", 25, "#0B2545", True)
    draw_round(draw, (500, 180, 1470, 710), "#FFFFFF")
    for gy in range(240, 690, 70):
        draw.line((530, gy, 1440, gy), fill="#E1EAF3", width=2)
    draw.line((530, grid_y, 1440, grid_y), fill="#64748B", width=4)
    draw.line([(550, 610), (720, 530), (890, 470), (1100, 410), (1360, 390)], fill="#E4572E", width=5)
    draw.line([(550, 490), (740, 480), (950, 460), (1180, 450), (1360, 445)], fill="#2563EB", width=5)
    draw.line([(550, 530), (760, 515), (940, 490), (1160, 470), (1360, 460)], fill="#10A37F", width=5)
    for idx, (text, desc) in enumerate([
        ("参考信号", "选择基准轴，不立即改图"),
        ("参与信号", "只校验参与行"),
        ("对齐值", "必须成为主刻度"),
        ("步长", "生成主刻度间隔"),
    ], 1):
        x = 540 + (idx - 1) * 220
        draw_round(draw, (x, 735, x + 175, 825), "#F8FAFD", "#C8D6E5")
        marker(draw, (x + 16, 735), idx)
        draw_text(draw, (x + 88, 765), text, 21, "#0B2545", True, "mm")
        draw_text(draw, (x + 88, 800), desc, 16, "#5B7087", False, "mm")
    images["axis"] = save_image(img, "06-y-axis-alignment.png")

    img, draw = base_canvas("实时跟随状态流转")
    stages = [
        ("未启动", "选择 DBC 和日志"),
        ("开始跟随", "读取已有内容"),
        ("跟随最新", "追加新行并滑动窗口"),
        ("用户缩放/拖动", "暂停自动跟随最新"),
        ("继续跟随", "恢复到最新窗口"),
        ("停止", "保留完整已解析数据"),
    ]
    x = 70
    for idx, (name, desc) in enumerate(stages, 1):
        draw_round(draw, (x, 220, x + 210, 350), "#F8FAFD", "#9DB7D6")
        marker(draw, (x + 20, 220), idx, "#0EA5A3")
        draw_text(draw, (x + 105, 265), name, 24, "#0B2545", True, "mm")
        draw_text(draw, (x + 105, 305), desc, 17, "#5B7087", False, "mm")
        if idx < len(stages):
            arrow(draw, (x + 218, 285), (x + 275, 285), "#2E74B5")
        x += 245
    draw_round(draw, (120, 505, 1480, 735), "#FFF7ED", "#FDBA74")
    draw_text(draw, (165, 545), "实时跟随期间的关键限制", 28, "#9A3412", True)
    restrictions = [
        "手动缩放或拖动只暂停自动跟随最新，不停止后台读取。",
        "跟随中禁用 Excel 导出，防止导出范围不完整。",
        "文件被截断或替换时停止跟随，并提示用户重新开始。",
        "窗口长度小于日志总时长时，只显示最近窗口范围。"
    ]
    for i, item in enumerate(restrictions):
        draw_text(draw, (170, 595 + i * 34), f"• {item}", 22, "#0B2545")
    images["follow"] = save_image(img, "07-realtime-follow.png")

    img, draw = base_canvas("导出与诊断信息")
    draw_round(draw, (80, 150, 720, 740), "#F8FAFD")
    draw_text(draw, (120, 190), "PNG 导出", 30, "#0B2545", True)
    draw_round(draw, (125, 255, 675, 570), "#FFFFFF", "#C8D6E5")
    for gy in range(310, 535, 55):
        draw.line((155, gy, 645, gy), fill="#E1EAF3", width=2)
    draw.line([(170, 500), (270, 450), (400, 380), (620, 340)], fill="#2563EB", width=5)
    draw_round(draw, (170, 590, 630, 685), "#FFFFFF", "#C8D6E5")
    draw_text(draw, (205, 620), "● soc   ● volt   ● current", 23, "#0B2545")
    draw_text(draw, (205, 655), "隐藏曲线不会进入图片和图例", 20, "#5B7087")
    draw_round(draw, (880, 150, 1520, 740), "#F8FAFD")
    draw_text(draw, (920, 190), "Excel 导出", 30, "#0B2545", True)
    headers = ["时间", "soc", "volt", "current"]
    for r in range(6):
        for c in range(4):
            x0 = 920 + c * 135
            y0 = 260 + r * 55
            fill = "#E8EEF5" if r == 0 else ("#E2F0D9" if (r + c) % 3 else "#E7E6E6")
            draw_round(draw, (x0, y0, x0 + 130, y0 + 48), fill, "#C8D6E5", 6)
            text = headers[c] if r == 0 else ("00:00:%02d" % (r * 2) if c == 0 else str(30 + r + c))
            draw_text(draw, (x0 + 65, y0 + 25), text, 18, "#0B2545", r == 0, "mm")
    draw_text(draw, (920, 625), "浅绿色=真实采样点；浅灰色=2 秒保持插值。", 22, "#0B2545", True)
    draw_text(draw, (920, 660), "空白=无可用值；第二个 Sheet 记录信号说明。", 20, "#5B7087")
    images["export"] = save_image(img, "08-export-diagnostics.png")

    return images


def set_cell_shading(cell, fill: str) -> None:
    tc_pr = cell._tc.get_or_add_tcPr()
    shd = tc_pr.find(qn("w:shd"))
    if shd is None:
        shd = OxmlElement("w:shd")
        tc_pr.append(shd)
    shd.set(qn("w:fill"), fill)


def set_cell_border(cell, color: str = BORDER) -> None:
    tc_pr = cell._tc.get_or_add_tcPr()
    borders = tc_pr.first_child_found_in("w:tcBorders")
    if borders is None:
        borders = OxmlElement("w:tcBorders")
        tc_pr.append(borders)
    for edge in ("top", "left", "bottom", "right", "insideH", "insideV"):
        tag = f"w:{edge}"
        element = borders.find(qn(tag))
        if element is None:
            element = OxmlElement(tag)
            borders.append(element)
        element.set(qn("w:val"), "single")
        element.set(qn("w:sz"), "4")
        element.set(qn("w:space"), "0")
        element.set(qn("w:color"), color)


def set_table_width(table, widths_cm: list[float]) -> None:
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    table.autofit = False
    widths_dxa = [round(width / 2.54 * 1440) for width in widths_cm]
    table_width_dxa = sum(widths_dxa)
    tbl_pr = table._tbl.tblPr
    tbl_width = tbl_pr.find(qn("w:tblW"))
    if tbl_width is None:
        tbl_width = OxmlElement("w:tblW")
        tbl_pr.append(tbl_width)
    tbl_width.set(qn("w:type"), "dxa")
    tbl_width.set(qn("w:w"), str(table_width_dxa))

    grid = table._tbl.tblGrid
    for child in list(grid):
        grid.remove(child)
    for width_dxa in widths_dxa:
        column = OxmlElement("w:gridCol")
        column.set(qn("w:w"), str(width_dxa))
        grid.append(column)

    for row in table.rows:
        set_row_cant_split(row)
        for idx, width in enumerate(widths_cm):
            if idx < len(row.cells):
                row.cells[idx].width = Cm(width)
                tc_width = row.cells[idx]._tc.get_or_add_tcPr().find(qn("w:tcW"))
                if tc_width is None:
                    tc_width = OxmlElement("w:tcW")
                    row.cells[idx]._tc.get_or_add_tcPr().append(tc_width)
                tc_width.set(qn("w:type"), "dxa")
                tc_width.set(qn("w:w"), str(widths_dxa[idx]))


def set_row_cant_split(row) -> None:
    tr_pr = row._tr.get_or_add_trPr()
    if tr_pr.find(qn("w:cantSplit")) is None:
        tr_pr.append(OxmlElement("w:cantSplit"))


def set_repeat_table_header(row) -> None:
    tr_pr = row._tr.get_or_add_trPr()
    header = tr_pr.find(qn("w:tblHeader"))
    if header is None:
        header = OxmlElement("w:tblHeader")
        tr_pr.append(header)
    header.set(qn("w:val"), "true")


def set_picture_alt_text(inline_shape, title: str, description: str) -> None:
    doc_pr = inline_shape._inline.docPr
    doc_pr.set("title", title)
    doc_pr.set("descr", description)


def set_run_font(run, size: float | None = None, bold: bool | None = None, color: RGBColor | None = None) -> None:
    run.font.name = FONT_NAME
    rfonts = run._element.rPr.rFonts
    rfonts.set(qn("w:eastAsia"), FONT_NAME)
    rfonts.set(qn("w:ascii"), FONT_NAME)
    rfonts.set(qn("w:hAnsi"), FONT_NAME)
    for attr in ["asciiTheme", "hAnsiTheme", "eastAsiaTheme", "cstheme"]:
        rfonts.attrib.pop(qn(f"w:{attr}"), None)
    if size is not None:
        run.font.size = Pt(size)
    if bold is not None:
        run.bold = bold
    if color is not None:
        run.font.color.rgb = color


def set_style_font(style, size: float | None = None, bold: bool | None = None, color: RGBColor | None = None) -> None:
    style.font.name = FONT_NAME
    rfonts = style._element.rPr.rFonts
    rfonts.set(qn("w:eastAsia"), FONT_NAME)
    rfonts.set(qn("w:ascii"), FONT_NAME)
    rfonts.set(qn("w:hAnsi"), FONT_NAME)
    for attr in ["asciiTheme", "hAnsiTheme", "eastAsiaTheme", "cstheme"]:
        rfonts.attrib.pop(qn(f"w:{attr}"), None)
    if size is not None:
        style.font.size = Pt(size)
    if bold is not None:
        style.font.bold = bold
    if color is not None:
        style.font.color.rgb = color


def style_document(doc: Document) -> None:
    section = doc.sections[0]
    section.page_width = Cm(21.0)
    section.page_height = Cm(29.7)
    section.top_margin = Cm(2.2)
    section.bottom_margin = Cm(2.0)
    section.left_margin = Cm(2.2)
    section.right_margin = Cm(2.2)
    section.header_distance = Cm(1.2)
    section.footer_distance = Cm(1.2)

    styles = doc.styles
    normal = styles["Normal"]
    set_style_font(normal, 10.5)
    normal.paragraph_format.space_after = Pt(6)
    normal.paragraph_format.line_spacing = 1.25

    for style_name, size, color, before, after in [
        ("Heading 1", 16, HEADING, 18, 10),
        ("Heading 2", 13, HEADING, 14, 7),
        ("Heading 3", 12, ACCENT, 10, 5),
    ]:
        style = styles[style_name]
        set_style_font(style, size, True, color)
        style.paragraph_format.space_before = Pt(before)
        style.paragraph_format.space_after = Pt(after)
        style.paragraph_format.keep_with_next = True

    for style_name in ["List Bullet", "List Number", "TOC 1", "TOC 2", "TOC 3"]:
        if style_name in styles:
            set_style_font(styles[style_name], 10.5)
    if "Caption" in styles:
        set_style_font(styles["Caption"], 9, False, MUTED)
        styles["Caption"].paragraph_format.space_before = Pt(4)
        styles["Caption"].paragraph_format.space_after = Pt(6)

    footer = section.footer.paragraphs[0]
    footer.alignment = WD_ALIGN_PARAGRAPH.CENTER
    run = footer.add_run("CANDataAnalyse 用户操作说明书  |  第 ")
    set_run_font(run, 9, color=MUTED)
    add_field(footer, "PAGE")
    run = footer.add_run(" 页")
    set_run_font(run, 9, color=MUTED)

    settings = doc.settings._element
    update_fields = settings.find(qn("w:updateFields"))
    if update_fields is None:
        update_fields = OxmlElement("w:updateFields")
        settings.append(update_fields)
    update_fields.set(qn("w:val"), "true")


def add_field(paragraph, field_code: str) -> None:
    run = paragraph.add_run()
    fld_char_begin = OxmlElement("w:fldChar")
    fld_char_begin.set(qn("w:fldCharType"), "begin")
    instr_text = OxmlElement("w:instrText")
    instr_text.set(qn("xml:space"), "preserve")
    instr_text.text = field_code
    fld_char_end = OxmlElement("w:fldChar")
    fld_char_end.set(qn("w:fldCharType"), "end")
    run._r.append(fld_char_begin)
    run._r.append(instr_text)
    run._r.append(fld_char_end)


def add_toc(doc: Document) -> None:
    p = doc.add_paragraph()
    run = p.add_run()
    fld_char = OxmlElement("w:fldChar")
    fld_char.set(qn("w:fldCharType"), "begin")
    instr = OxmlElement("w:instrText")
    instr.set(qn("xml:space"), "preserve")
    instr.text = 'TOC \\o "1-3" \\h \\z \\u'
    fld_char2 = OxmlElement("w:fldChar")
    fld_char2.set(qn("w:fldCharType"), "separate")
    fld_char3 = OxmlElement("w:fldChar")
    fld_char3.set(qn("w:fldCharType"), "end")
    run._r.append(fld_char)
    run._r.append(instr)
    run._r.append(fld_char2)
    run._r.append(fld_char3)
    p.add_run("请在 Word 中右键目录并选择“更新域”以生成最终页码。")


def chinese_number(value: int) -> str:
    numerals = {
        0: "零",
        1: "一",
        2: "二",
        3: "三",
        4: "四",
        5: "五",
        6: "六",
        7: "七",
        8: "八",
        9: "九",
        10: "十",
    }
    if value <= 10:
        return numerals[value]
    if value < 20:
        return "十" + numerals[value % 10]
    tens, ones = divmod(value, 10)
    return numerals[tens] + "十" + (numerals[ones] if ones else "")


def reset_heading_counters() -> None:
    global CURRENT_CHAPTER
    HEADING_COUNTERS[1] = 0
    HEADING_COUNTERS[2] = 0
    HEADING_COUNTERS[3] = 0
    CURRENT_CHAPTER = 0
    FIGURE_COUNTERS.clear()
    TABLE_COUNTERS.clear()


def strip_manual_number(text: str, level: int) -> str:
    if level == 1:
        return re.sub(r"^\d+\s+", "", text).strip()
    if level == 2:
        return re.sub(r"^\d+\.\d+\s+", "", text).strip()
    return text.strip()


def add_heading(doc: Document, text: str, level: int, numbered: bool = True) -> None:
    global CURRENT_CHAPTER
    heading_text = strip_manual_number(text, level)
    if numbered and level == 1 and not heading_text.startswith("附录"):
        HEADING_COUNTERS[1] += 1
        CURRENT_CHAPTER = HEADING_COUNTERS[1]
        HEADING_COUNTERS[2] = 0
        HEADING_COUNTERS[3] = 0
        heading_text = f"{chinese_number(HEADING_COUNTERS[1])}、{heading_text}"
    elif numbered and level == 2:
        HEADING_COUNTERS[2] += 1
        HEADING_COUNTERS[3] = 0
        heading_text = f"（{chinese_number(HEADING_COUNTERS[2])}）{heading_text}"
    elif numbered and level == 3:
        HEADING_COUNTERS[3] += 1

    p = doc.add_heading(heading_text, level=level)
    if level == 1 and numbered and (
        HEADING_COUNTERS[1] > 1 or heading_text.startswith("附录")
    ):
        p.paragraph_format.page_break_before = True
    for run in p.runs:
        set_run_font(run)


def add_para(doc: Document, text: str, bold_prefix: str | None = None) -> None:
    p = doc.add_paragraph()
    if bold_prefix and text.startswith(bold_prefix):
        r = p.add_run(bold_prefix)
        set_run_font(r, bold=True)
        r = p.add_run(text[len(bold_prefix):])
        set_run_font(r)
    else:
        r = p.add_run(text)
        set_run_font(r)


def add_bullets(doc: Document, items: list[str]) -> None:
    for item in items:
        p = doc.add_paragraph(style="List Bullet")
        run = p.add_run(item)
        set_run_font(run)


def add_steps(doc: Document, items: list[str]) -> None:
    for item in items:
        p = doc.add_paragraph(style="List Number")
        run = p.add_run(item)
        set_run_font(run)


def normalize_paragraph_fonts(paragraph) -> None:
    for run in paragraph.runs:
        set_run_font(run)


def normalize_table_fonts(table) -> None:
    for row in table.rows:
        for cell in row.cells:
            for paragraph in cell.paragraphs:
                normalize_paragraph_fonts(paragraph)
            for nested in cell.tables:
                normalize_table_fonts(nested)


def normalize_document_fonts(doc: Document) -> None:
    for paragraph in doc.paragraphs:
        normalize_paragraph_fonts(paragraph)
    for table in doc.tables:
        normalize_table_fonts(table)
    for section in doc.sections:
        for paragraph in section.header.paragraphs:
            normalize_paragraph_fonts(paragraph)
        for paragraph in section.footer.paragraphs:
            normalize_paragraph_fonts(paragraph)


def add_note(doc: Document, title: str, body: str, fill: str = LIGHT_GRAY) -> None:
    p = doc.add_paragraph()
    p.paragraph_format.left_indent = Cm(0.25)
    p.paragraph_format.right_indent = Cm(0.25)
    p.paragraph_format.space_before = Pt(4)
    p.paragraph_format.space_after = Pt(8)
    p_pr = p._p.get_or_add_pPr()
    shading = OxmlElement("w:shd")
    shading.set(qn("w:fill"), fill)
    p_pr.append(shading)
    borders = OxmlElement("w:pBdr")
    for edge in ("top", "left", "bottom", "right"):
        border = OxmlElement(f"w:{edge}")
        border.set(qn("w:val"), "single")
        border.set(qn("w:sz"), "4")
        border.set(qn("w:space"), "4")
        border.set(qn("w:color"), "D8E1EC")
        borders.append(border)
    p_pr.append(borders)
    r = p.add_run(f"{title}：")
    set_run_font(r, 10.5, True, ACCENT)
    r = p.add_run(body)
    set_run_font(r, 10.5)


def add_caption(doc: Document, text: str) -> None:
    p = doc.add_paragraph(style="Caption")
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run(text)
    set_run_font(r, 9, color=MUTED)
    p.paragraph_format.keep_with_next = text.startswith("表 ")


def next_figure_caption(title: str) -> str:
    chapter = CURRENT_CHAPTER or HEADING_COUNTERS[1] or 0
    FIGURE_COUNTERS[chapter] = FIGURE_COUNTERS.get(chapter, 0) + 1
    return f"图 {chapter}-{FIGURE_COUNTERS[chapter]} {title}"


def next_table_caption(title: str) -> str:
    chapter = CURRENT_CHAPTER or HEADING_COUNTERS[1] or 0
    TABLE_COUNTERS[chapter] = TABLE_COUNTERS.get(chapter, 0) + 1
    return f"表 {chapter}-{TABLE_COUNTERS[chapter]} {title}"


def add_figure(doc: Document, image_path: Path, title: str) -> None:
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    p.paragraph_format.keep_with_next = True
    run = p.add_run()
    picture = run.add_picture(str(image_path), width=Cm(15.5))
    set_picture_alt_text(picture, title, f"{title}，用于说明本节界面区域和操作关系。")
    add_caption(doc, next_figure_caption(title))


def add_table(doc: Document, headers: list[str], rows: list[list[str]], widths: list[float], title: str | None = None) -> None:
    if title:
        add_caption(doc, next_table_caption(title))
    table = doc.add_table(rows=1, cols=len(headers))
    set_table_width(table, widths)
    set_repeat_table_header(table.rows[0])
    for idx, header in enumerate(headers):
        cell = table.rows[0].cells[idx]
        cell.vertical_alignment = WD_ALIGN_VERTICAL.CENTER
        set_cell_shading(cell, LIGHT_BLUE)
        set_cell_border(cell)
        p = cell.paragraphs[0]
        p.alignment = WD_ALIGN_PARAGRAPH.CENTER
        r = p.add_run(header)
        set_run_font(r, 9.5, True, ACCENT)
    for row in rows:
        cells = table.add_row().cells
        for idx, text in enumerate(row):
            set_cell_border(cells[idx])
            cells[idx].vertical_alignment = WD_ALIGN_VERTICAL.CENTER
            p = cells[idx].paragraphs[0]
            if idx == 0:
                p.alignment = WD_ALIGN_PARAGRAPH.CENTER
            else:
                p.alignment = WD_ALIGN_PARAGRAPH.LEFT
            r = p.add_run(text)
            set_run_font(r, 9.5)
    doc.add_paragraph()


def add_region_table(doc: Document, title: str, labels: list[tuple[str, str]], caption_title: str) -> None:
    add_caption(doc, next_table_caption(caption_title))
    table = doc.add_table(rows=3, cols=3)
    set_table_width(table, [5.0, 5.0, 5.0])
    set_repeat_table_header(table.rows[0])
    merged = table.cell(0, 0).merge(table.cell(0, 2))
    set_cell_shading(merged, "DDEAF7")
    set_cell_border(merged, "9FB8D4")
    p = merged.paragraphs[0]
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run(title)
    set_run_font(r, 11, True, ACCENT)

    while len(labels) < 6:
        labels.append(("", ""))
    idx = 0
    for row_idx in range(1, 3):
        for col_idx in range(3):
            cell = table.cell(row_idx, col_idx)
            set_cell_shading(cell, "F8FAFD")
            set_cell_border(cell, "C8D6E5")
            code, desc = labels[idx]
            p = cell.paragraphs[0]
            r = p.add_run(code)
            set_run_font(r, 10, True, HEADING)
            if desc:
                r = p.add_run(f"\n{desc}")
                set_run_font(r, 9)
            idx += 1
    doc.add_paragraph()


def cover(doc: Document) -> None:
    for _ in range(3):
        doc.add_paragraph()
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run("CANDataAnalyse")
    set_run_font(r, 28, True, ACCENT)
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run("CAN 数据分析上位机用户操作说明书")
    set_run_font(r, 20, True, HEADING)
    doc.add_paragraph()
    p = doc.add_paragraph()
    p.alignment = WD_ALIGN_PARAGRAPH.CENTER
    r = p.add_run("适用于 DBC 导入、ASC/CSV 日志分析、曲线查看、实时跟随与导出操作")
    set_run_font(r, 11, color=MUTED)
    for _ in range(8):
        doc.add_paragraph()
    add_table(doc, ["项目", "内容"], [
        ["文档版本", "V1.1"],
        ["软件范围", "CANDataAnalyse 桌面应用"],
        ["适用平台", "Windows 10/11 x64，.NET 8"],
        ["文档日期", "2026-07-10"],
    ], [4.0, 11.0])
    doc.add_page_break()


def revision_record(doc: Document) -> None:
    add_heading(doc, "修订记录", 1, numbered=False)
    add_table(doc, ["版本", "日期", "修订内容", "说明"], [
        ["V1.0", "2026-07-09", "创建用户操作说明书初版", "覆盖当前主要功能与操作流程"],
        ["V1.1", "2026-07-10", "完成内容终审与结构修订", "修正图表关系、Excel 数据规则、操作说明和文档结构"],
    ], [2.0, 3.0, 6.5, 4.5])
    doc.add_page_break()


def overview(doc: Document) -> None:
    add_heading(doc, "1 软件概述", 1)
    add_para(doc, "CANDataAnalyse 是一款用于离线分析 CAN 报文日志的 Windows 桌面应用。用户可以导入 DBC 文件和 ASC/CSV 日志文件，选择需要观察的信号，生成交互式曲线，并完成测量、刻度对齐、实时跟随、PNG 图片导出和 Excel 数据导出。")
    add_para(doc, "本软件面向 BMS、电池包、整车控制、测试验证和现场问题分析等场景。软件不直接连接 CAN 硬件设备，当前重点是对已有日志文件进行可靠解析、可视化和结果导出。")
    add_table(doc, ["能力", "说明"], [
        ["DBC 导入", "加载 DBC 报文与信号定义，按报文组织信号树。"],
        ["ASC 解析", "解析 Classic CAN ASC 日志，统计错误行、远程帧、错误帧和时间异常。"],
        ["CSV 解析", "通过 CSV 模板识别列结构，支持模板自动发现和匹配详情。"],
        ["信号解码", "根据 DBC 将原始数据帧转换为物理信号时间序列。"],
        ["曲线分析", "支持单图叠加、每信号子图、多 Y 轴、刻度对齐和测量游标。"],
        ["实时跟随", "跟随增长中的日志文件，持续追加曲线数据。"],
        ["结果导出", "导出当前曲线 PNG，或导出包含真实采样点及 2 秒保持插值的 Excel 数据。"],
    ], [4.0, 11.0], "软件主要能力说明")
    add_note(doc, "重要概念", "悬停读值、A/B 测量和统计只使用真实采样点。曲线显示与 Excel 导出可按最多 2 秒的“保持上一帧”规则补充插值；Excel 会用不同底色区分真实采样值和插值值。")


def environment(doc: Document) -> None:
    add_heading(doc, "2 运行环境与启动", 1)
    add_heading(doc, "2.1 运行环境", 2)
    add_bullets(doc, [
        "操作系统：Windows 10/11 x64。",
        ".NET 环境：.NET 8。",
        "建议屏幕：1920 x 1080 或更高分辨率。",
        "输入文件：DBC、ASC、CSV、CSV 模板文件。",
    ])
    add_heading(doc, "2.2 启动方式", 2)
    add_steps(doc, [
        "进入完整的应用发布目录或调试输出目录。软件采用目录运行方式，不提供单独安装向导。",
        "双击运行 CanDataAnalyse.App.exe。",
        "程序启动后，主窗口居中显示。",
        "请勿只复制可执行文件；应保留同目录程序集、运行文件以及 Templates 子目录。",
        "如需使用 CSV 模板，请确认应用程序根目录下存在 Templates 目录，或通过模板编辑器保存模板。",
    ])
    add_note(doc, "说明", "开发环境下也可以通过 Visual Studio 打开 code/CANDataAnalyse.sln，并将 CanDataAnalyse.App 设置为启动项目。")
    add_heading(doc, "2.3 界面语言", 2)
    add_para(doc, "主窗口右上角提供“语言 / Language”入口，可在简体中文和 English 之间切换。首次启动时默认跟随系统语言；系统语言不受支持时使用简体中文。手动选择的语言会保存到本地，并在下次启动时继续使用。")
    add_note(doc, "状态保持", "切换语言不会重新加载 DBC、日志或 CSV 模板，也不会改变已选信号、曲线视窗、实时跟随和导出状态。DBC 报文名、信号名、单位、文件名及用户模板名保持原文。")
    add_heading(doc, "2.4 快速开始", 2)
    add_steps(doc, [
        "打开与日志匹配的 DBC 文件。",
        "打开 ASC 或 CSV 日志；CSV 需要等待模板自动匹配完成。",
        "在信号树中搜索并勾选目标信号。",
        "点击“生成曲线”，等待解析和解码完成。",
        "使用缩放、平移、测量游标和 Y 轴工具分析曲线。",
        "根据需要导出当前视图 PNG 或完整数据 Excel。",
    ])


def main_window(doc: Document) -> None:
    add_heading(doc, "3 主界面说明", 1)
    add_para(doc, "主界面由顶部工具栏、左侧信号选择区、中部图例/当前值区、右侧曲线分析区和底部状态诊断区组成。用户的大部分操作均围绕“导入文件、选择信号、生成曲线、分析曲线、导出结果”展开。")
    add_para(doc, "主界面的区域关系见图 3-1。该图是功能布局示意，不用于表示精确像素尺寸；图中编号与表 3-1 一一对应。")
    add_figure(doc, MANUAL_IMAGES["main"], "主界面布局区域标注图")
    add_region_table(doc, "主界面布局示意", [
        ("① 顶部工具栏", "打开 DBC、打开日志、CSV 模板、生成曲线、导出和实时跟随。"),
        ("② 信号选择区", "浏览 DBC 报文，搜索并勾选信号。"),
        ("③ 图例/当前值区", "显示曲线颜色、当前值、线宽和 Y 轴按钮。"),
        ("④ 曲线分析区", "显示单图叠加或每信号子图。"),
        ("⑤ 状态诊断区", "显示文件名、进度、统计和 CSV 匹配状态。"),
    ], "主界面布局区域说明")
    add_table(doc, ["区域", "主要功能", "操作说明"], [
        ["顶部工具栏", "文件导入、曲线生成、导出、实时跟随", "按从左到右的流程完成主要操作。"],
        ["信号选择区", "信号搜索、勾选、仅显示已选", "勾选状态决定下次生成曲线时使用的信号集合。"],
        ["图例/当前值区", "当前值、隐藏/显示、线宽、Y 轴", "点击信号行可隐藏或显示曲线，Y 按钮用于显示物理 Y 轴。"],
        ["曲线分析区", "缩放、平移、测量、刻度对齐", "鼠标滚轮缩放，拖动平移，工具按钮执行适配和恢复。"],
        ["底部状态区", "解析统计、诊断和模板状态", "用于确认导入、生成、匹配和导出状态。"],
    ], [3.0, 5.0, 7.0], "主界面区域功能说明")


def dbc_section(doc: Document) -> None:
    add_heading(doc, "4 DBC 文件操作", 1)
    add_heading(doc, "4.1 打开 DBC", 2)
    add_steps(doc, [
        "点击顶部工具栏中的“打开 DBC”。",
        "在文件选择窗口中选择 .dbc 文件。",
        "加载成功后，左侧信号树显示 DBC 中的报文和信号。",
        "如果 DBC 只有警告，文件仍可加载，警告数量显示在状态信息中。",
        "如果 DBC 存在阻断错误或没有有效报文，系统将保留原有 DBC 状态并显示错误提示。",
    ])
    add_heading(doc, "4.2 信号树使用", 2)
    add_para(doc, "信号树按 DBC 报文顺序展示，每个报文下包含其信号。搜索框支持按信号名、报文名、十六进制 ID、十进制 ID 和单位过滤。搜索不会改变勾选状态。")
    add_table(doc, ["操作", "结果"], [
        ["勾选信号", "信号进入下次生成曲线的选择集合。"],
        ["取消勾选", "下次生成曲线时不再包含该信号；已生成曲线不会自动清空。"],
        ["仅显示已选信号", "只显示已勾选信号及其父报文。"],
        ["清空选择", "取消所有已选信号。"],
        ["折叠信号面板", "隐藏信号树，扩大右侧曲线区域。"],
    ], [5.0, 10.0], "信号树常用操作说明")
    add_note(doc, "注意", "生成曲线期间信号选择区会被限制操作，以避免旧任务结果覆盖新的工作区状态。")


def log_section(doc: Document) -> None:
    add_heading(doc, "5 日志文件操作", 1)
    add_heading(doc, "5.1 打开 ASC 日志", 2)
    add_steps(doc, [
        "点击“打开日志”。",
        "选择 .asc 文件。",
        "系统记录当前日志文件路径，并在底部状态区显示文件名。",
        "ASC 文件不需要 CSV 模板，CSV 模板相关审核状态显示为“不适用”。",
    ])
    add_note(doc, "ASC 支持范围", "当前版本面向 Classic CAN，支持标准帧、扩展帧、Rx/Tx、DLC 0 至 8 和 0 至 8 字节数据。CAN FD 不在当前支持范围内；远程帧和错误帧会统计但不进入信号解码。")
    add_heading(doc, "5.2 打开 CSV 日志", 2)
    add_steps(doc, [
        "点击“打开日志”。",
        "选择 .csv 文件。",
        "系统执行 CSV 模板自动匹配。",
        "若匹配成功，底部状态区显示匹配模板名称。",
        "若匹配失败，可点击“匹配详情”查看各候选模板失败原因，也可更换或编辑模板。",
    ])
    add_para(doc, "CSV 从导入到模板保存的处理关系见图 5-1。自动搜索范围仅限应用程序根目录下 Templates 目录中的 .cantemplate 文件。")
    add_figure(doc, MANUAL_IMAGES["csv"], "CSV 模板匹配与编辑流程")
    add_region_table(doc, "CSV 模板匹配状态示意", [
        ("① 匹配状态", "显示通过、失败、验证中或不适用。"),
        ("② 重新验证", "重新对当前 CSV 和模板执行匹配验证。"),
        ("③ 更换模板", "从应用根目录模板库中选择模板。"),
        ("④ 编辑模板", "打开当前自动选中或当前使用的模板。"),
        ("⑤ 匹配详情", "查看候选模板结构预检和未知值诊断。"),
        ("⑥ 取消验证", "大文件验证过程中可取消。"),
    ], "CSV 模板匹配状态说明")
    add_heading(doc, "5.3 拖拽导入", 2)
    add_para(doc, "除工具栏按钮外，也可以把文件从资源管理器拖入主窗口。一次最多导入一个 DBC 和一个日志文件；日志可以是 ASC 或 CSV。悬停层会显示识别到的文件类型和文件名。若当前工作区已有同类文件，系统会在替换前请求确认。")
    add_note(doc, "限制", "生成曲线或实时跟随期间不接受拖拽导入。文件夹、未知扩展名、多个 DBC 或多个日志会在导入前被拒绝。拖入 CSV 后与按钮导入一样立即执行模板自动发现。")
    add_heading(doc, "5.4 导入统计", 2)
    add_table(doc, ["统计项", "含义"], [
        ["数据帧", "成功解析并用于解码的数据帧数量。"],
        ["错误行", "候选帧格式存在错误或无法解析的日志行数量。"],
        ["跳过", "不参与后续解码的帧或行。"],
        ["远程帧", "识别到的远程帧数量，通常不输出为信号数据。"],
        ["错误帧", "日志中的错误帧数量。"],
        ["未知 ID", "日志中存在但 DBC 中未定义的报文 ID 数量。"],
        ["解码失败", "已选信号因数据长度、信号定义等原因无法解码的次数。"],
        ["未出现信号", "已选信号在最新生成结果中没有真实采样点。"],
    ], [4.0, 11.0], "日志导入统计项说明")


def csv_template_section(doc: Document) -> None:
    add_heading(doc, "6 CSV 模板编辑器", 1)
    add_para(doc, "CSV 模板用于描述 CSV 日志的编码、分隔符、表头行数、列位置和字段格式。不同设备或上位机导出的 CSV 往往没有统一列名和取值，因此 CSV 日志必须通过模板解释。模板文件扩展名为 .cantemplate，自动匹配只扫描应用程序根目录下的 Templates 目录。")
    add_heading(doc, "6.1 模板字段", 2)
    add_para(doc, "编辑器中的列号从 1 开始。时间、CAN ID、DLC 和 Data 是数据帧解析的核心字段；通道、方向、帧格式和帧类型可按日志结构选填。未配置帧格式列时，系统按 CAN ID 推断标准帧或扩展帧；未配置帧类型列时，默认按数据帧处理。")
    add_table(doc, ["字段类型", "说明", "示例"], [
        ["时间戳", "定义时间列及时间解析方式。", "秒数、毫秒、日期时间字符串"],
        ["通道", "可读取日志中的通道信息，当前不参与过滤。", "1、CAN1"],
        ["ID", "CAN ID 字段，支持十六进制或十进制。", "0x1801FFF4、402784244"],
        ["方向", "接收或发送方向。", "Rx、Tx、Receive、Transmit"],
        ["帧格式", "标准帧或扩展帧。", "Standard、Extended"],
        ["帧类型", "数据帧、远程帧或错误帧。", "Data、Remote、Error"],
        ["DLC", "数据长度。", "0 到 8"],
        ["Data", "数据字节，可以是单列或多列。", "11 22 33 44、11223344、多列 Data0-Data7"],
    ], [3.5, 7.0, 4.5], "CSV 模板字段类型说明")
    add_table(doc, ["基础设置", "说明", "建议"], [
        ["编码", "支持 UTF-8 和 GBK；模板声明必须与文件实际编码一致。", "出现乱码或结构预检失败时优先核对编码。"],
        ["分隔符", "用于切分 CSV 字段，例如逗号、分号或制表符。", "以原文件实际分隔符为准。"],
        ["表头行数", "正式数据开始前需要跳过的行数。", "包含标题、说明行和列名行。"],
        ["模板名称", "显示在模板选择、匹配状态和详情窗口中。", "使用能说明设备或导出工具的名称。"],
    ], [3.0, 7.0, 5.0], "CSV 模板基础设置说明")
    add_heading(doc, "6.2 时间戳说明", 2)
    add_para(doc, "模板中的时间戳设置用于告诉系统如何将 CSV 字段转换为相对时间。所有正式曲线均以第一个有效数据帧为时间零点。")
    add_table(doc, ["时间类型", "适用原始值", "单位/格式串规则"], [
        ["相对时间数值", "0.125、1500、1500000", "选择秒、毫秒或微秒；不填写格式串。"],
        ["Unix 时间戳", "1719727512.125", "选择秒、毫秒或微秒；不填写格式串。"],
        ["完整日期时间", "2026/06/30 14:05:12.123", "必须填写与原文严格一致的 .NET 格式串。"],
        ["仅时分秒", "14:05:12.123", "必须填写与原文严格一致的 .NET 格式串。"],
        ["时分秒并忽略末段", "14:05:12.123.456", "使用内置兼容规则并忽略最后的 .456；不填写格式串。"],
    ], [4.0, 6.5, 4.5], "CSV 时间戳类型说明")
    add_table(doc, ["数值单位", "原始值示例", "换算结果"], [
        ["秒", "1.5", "1.5 秒"],
        ["毫秒", "1500", "1.5 秒"],
        ["微秒", "1500000", "1.5 秒"],
    ], [3.5, 5.0, 6.5], "CSV 数值时间单位说明")
    add_table(doc, ["原始时间示例", ".NET 格式串示例", "说明"], [
        ["2026/06/30 14:05:12.123", "yyyy/MM/dd HH:mm:ss.fff", "完整日期时间。"],
        ["2026-06-30 14:05:12", "yyyy-MM-dd HH:mm:ss", "不含毫秒。"],
        ["14:05:12.123", "HH:mm:ss.fff", "仅时分秒。"],
    ], [5.2, 5.8, 4.0], "CSV 文本时间格式串示例")
    add_note(doc, "格式串规则", "格式串只用于“完整日期时间”和“仅时分秒”。解析采用严格匹配，不会在失败后尝试模糊格式。格式串中的大小写有含义，例如 MM 表示月份、mm 表示分钟、fff 表示毫秒。")
    add_heading(doc, "6.3 CAN ID、Data 与文本映射", 2)
    add_table(doc, ["设置", "可选值", "说明"], [
        ["CAN ID 进制", "十六进制 / 十进制", "十六进制可使用 0x 前缀或纯十六进制文本；必须与文件实际含义一致。"],
        ["单列 Data", "11 22 33 44 / 11223344", "同一列可使用空格分隔字节，也可使用连续偶数位十六进制文本。"],
        ["多列 Data", "Data0 至 Data7", "按配置列顺序读取，每列表示一个十六进制字节。"],
        ["帧格式别名", "standard、std、扩展帧、ext 等", "可为标准帧和扩展帧分别配置多个别名，匹配忽略大小写和首尾空格。"],
        ["帧类型别名", "data、remote、error 等", "远程帧和错误帧参与统计，但不进入信号解码。"],
    ], [3.5, 5.0, 6.5], "CSV 数据格式与文本映射说明")
    add_note(doc, "别名冲突", "同一个原始别名不能同时映射到多个目标值。已配置帧格式或帧类型列时，无法识别的非空值会使该行解析失败，并在匹配详情中显示字段名称、原始值和出现次数。")
    add_heading(doc, "6.4 模板测试与保存", 2)
    add_steps(doc, [
        "在模板编辑器中选择或填写字段映射。",
        "点击“开始测试”预览当前 CSV 的解析结果。",
        "检查预览表中时间、ID、DLC 和 Data 是否正确。",
        "若诊断区出现未知字段值，应根据字段名称和原始值修改模板映射。",
        "测试通过后点击“保存模板”。模板默认保存到应用程序根目录下的 Templates 目录。",
    ])
    add_para(doc, "编辑器各区域的对应关系见图 6-1。该图是结构示意；字段的实际可用项和提示文本以当前软件界面为准。")
    add_figure(doc, MANUAL_IMAGES["csv_editor"], "CSV 模板编辑器界面结构图")
    add_region_table(doc, "CSV 模板编辑器示意", [
        ("① 基本信息", "模板名称、编码、分隔符。"),
        ("② 字段映射", "选择时间、ID、DLC、Data 等列。"),
        ("③ 格式设置", "配置时间类型、ID 进制和 Data 结构。"),
        ("④ 预览区域", "显示成功解析的预览行。"),
        ("⑤ 诊断区域", "显示失败行和字段错误。"),
        ("⑥ 保存/测试", "保存模板或执行预览测试。"),
    ], "CSV 模板编辑器区域说明")


def generation_section(doc: Document) -> None:
    add_heading(doc, "7 曲线生成流程", 1)
    add_para(doc, "曲线生成是软件的核心工作流。系统会按当前 DBC、当前日志、当前 CSV 模板和已选信号执行解析、解码和曲线数据构建。")
    add_steps(doc, [
        "确认已加载有效 DBC。",
        "确认已加载 ASC 或 CSV 日志。",
        "如果日志是 CSV，确认模板匹配状态通过。",
        "在左侧信号树中勾选需要分析的信号。",
        "点击顶部工具栏“生成曲线”。",
        "等待进度完成；如需中止，点击“取消”。",
        "生成完成后，右侧显示曲线，底部显示统计和诊断摘要。",
    ])
    add_table(doc, ["阻断条件", "系统行为"], [
        ["未加载 DBC", "禁止生成并提示用户先打开 DBC。"],
        ["未加载日志", "禁止生成并提示用户先打开日志。"],
        ["CSV 模板无效", "禁止生成并提示模板错误或匹配失败。"],
        ["未选择信号", "禁止生成并提示至少选择一个信号。"],
        ["生成中重复点击", "禁止重复启动，只允许取消。"],
    ], [4.0, 11.0], "曲线生成阻断条件说明")
    add_note(doc, "结果生命周期", "更换 DBC、日志或模板后，当前曲线结果会被清空；生成后修改信号勾选状态不会自动重跑，需要再次点击“生成曲线”。")


def chart_section(doc: Document) -> None:
    add_heading(doc, "8 曲线分析功能", 1)
    add_heading(doc, "8.1 显示模式", 2)
    add_table(doc, ["模式", "说明", "适用场景"], [
        ["单图叠加", "所有可见信号显示在同一绘图区，可配合多 Y 轴分析。", "比较不同信号的相对时间关系。"],
        ["每信号子图", "每个信号独立绘图区，共享 X 轴。", "信号数量较多或单位差异明显时。"],
    ], [3.0, 7.0, 5.0], "曲线显示模式说明")
    add_heading(doc, "8.2 基础交互", 2)
    add_table(doc, ["操作", "说明"], [
        ["鼠标滚轮", "以鼠标位置为中心缩放。"],
        ["鼠标拖动", "平移当前视图。"],
        ["仅适配 X 轴", "恢复完整时间范围，不改变 Y 轴范围。"],
        ["仅适配 Y 轴", "按当前 X 窗口重新适配 Y 轴范围。"],
        ["恢复全局", "恢复完整时间范围并清除手动 Y 轴状态。"],
        ["点击图例行", "隐藏或显示对应曲线。"],
    ], [5.0, 10.0], "曲线基础交互说明")
    add_heading(doc, "8.3 图例、线宽与真实采样点", 2)
    add_para(doc, "图表内部左侧的“图例 / 当前值”区与主窗口信号树职责不同：信号树决定下次生成哪些信号，图例区负责当前曲线的读值、隐藏/显示、线宽和物理 Y 轴。")
    add_table(doc, ["图例控件", "作用", "补充说明"], [
        ["信号行", "点击后隐藏或显示当前曲线。", "只改变可见性，不删除数据，也不恢复全局视图。"],
        ["颜色点和线段", "标识曲线颜色及当前线宽。", "颜色按 DBC 中的稳定顺序分配。"],
        ["线宽按钮", "设置当前曲线线宽。", "默认 1.5，可设置 0.5 至 6；常用预设为 1、1.5、2、3、4。"],
        ["Y 按钮", "显示或隐藏当前曲线的物理 Y 轴。", "只在单图叠加模式显示，同一时间最多显示 4 根物理 Y 轴。"],
        ["悬停提示", "查看点数、最小值、最大值和平均值。", "统计只使用真实采样点。"],
    ], [3.2, 6.0, 5.8], "图例与曲线样式控件说明")
    add_para(doc, "缩放到当前视窗内真实采样点较少时，系统会显示真实采样点标记；视窗内点数较多时隐藏标记，以避免图面拥挤。增大线宽后，标记尺寸会保持高于线宽，便于区分真实点和保持线。")
    add_heading(doc, "8.4 真实值与显示插值", 2)
    add_para(doc, "曲线显示层按“保持上一帧”方式连接相邻采样点。相邻真实点间隔不超过 2 秒时保持前值；超过 2 秒时最多保持到上一采样时间加 2 秒，随后断开，到下一真实点重新开始。")
    add_table(doc, ["项目", "依据"], [
        ["悬停读值", "真实采样点。"],
        ["A/B 测量值", "真实采样点。"],
        ["ΔY", "B 点真实值减去 A 点真实值。"],
        ["统计信息", "真实采样点。"],
        ["Excel 导出", "以真实采样时间并集为主时间轴；真实值和 2 秒保持插值均可写入，并以底色区分。"],
        ["显示线段", "可能包含保持显示或断点辅助。"],
    ], [4.0, 11.0], "真实采样点与显示辅助线依据说明")
    add_para(doc, "曲线分析区的功能位置见图 8-1，图中编号与后续区域说明表对应。")
    add_figure(doc, MANUAL_IMAGES["chart"], "曲线分析区标注图")
    add_region_table(doc, "曲线分析区示意", [
        ("① 视图模式", "切换单图叠加或每信号子图。"),
        ("② 图例/当前值", "显示颜色、数值、单位、线宽和 Y 按钮。"),
        ("③ 曲线区域", "显示信号曲线和网格。"),
        ("④ 测量游标", "开启后拖动 A/B 手柄。"),
        ("⑤ 适配按钮", "适配 X、适配 Y、恢复全局。"),
        ("⑥ 诊断提示", "显示单位不一致、未出现等提示。"),
    ], "曲线分析区区域说明")


def y_axis_section(doc: Document) -> None:
    add_heading(doc, "9 多 Y 轴与刻度对齐", 1)
    add_heading(doc, "9.1 多 Y 轴", 2)
    add_para(doc, "在单图叠加模式下，不同信号可能具有不同单位和数值范围。未单独显示物理 Y 轴的可见曲线使用默认 Y 轴；用户可以点击图例行中的 Y 按钮，为对应曲线显示独立物理 Y 轴。系统同一时间最多显示 4 根可见物理 Y 轴。每信号子图模式使用各子图自身 Y 轴，因此不显示图例行 Y 按钮。")
    add_note(doc, "注意", "隐藏曲线时，对应曲线和 Y 轴将同步隐藏；再次显示曲线时，系统会重新按当前状态恢复该曲线的 Y 轴和刻度。")
    add_heading(doc, "9.2 刻度对齐", 2)
    add_para(doc, "刻度对齐用于将多个物理 Y 轴的指定刻度值对齐到同一水平网格线。例如，可以让 12.5 V、0 A 和 50 % 在同一水平位置显示，便于观察不同物理量在同一时间段的关联变化。")
    add_steps(doc, [
        "确保当前处于单图叠加模式。",
        "点击工具区“刻度对齐”。",
        "选择参考信号。",
        "勾选参与对齐的信号。",
        "为每个参与信号填写对齐值和步长。",
        "点击“应用”。",
        "如需恢复普通显示，点击“清除”。",
    ])
    add_para(doc, "图 9-1 展示不同单位的指定刻度值如何落在同一水平网格线。刻度对齐只改变显示轴范围和主刻度，不改变解码值、悬停值、测量值、统计或 Excel 数据。")
    add_figure(doc, MANUAL_IMAGES["axis"], "多 Y 轴刻度对齐示意图")
    add_table(doc, ["字段", "说明"], [
        ["参考信号", "作为刻度对齐的基准曲线。选择参考信号本身不会立即改变图表，只有应用后才生效。"],
        ["参与", "只有勾选参与的可见信号才会校验对齐值和步长。"],
        ["对齐值", "需要出现在 Y 轴主刻度上的物理值。"],
        ["步长", "以对齐值为锚点生成主刻度的间隔，必须为正数。"],
        ["应用", "全部参与行校验通过后一次性应用；任一参与行非法时不会部分提交。"],
        ["清除", "清除所有刻度对齐状态。"],
    ], [3.5, 11.5], "刻度对齐字段说明")
    add_region_table(doc, "刻度对齐弹窗示意", [
        ("① 参考信号", "选择基准轴。"),
        ("② 参与复选框", "决定该信号是否参与对齐。"),
        ("③ 对齐值", "必须显示为主刻度。"),
        ("④ 步长", "生成主刻度的间隔。"),
        ("⑤ 应用", "校验后统一提交。"),
        ("⑥ 清除", "移除对齐设置。"),
    ], "刻度对齐弹窗字段说明")


def cursor_follow_export_section(doc: Document) -> None:
    add_heading(doc, "10 测量游标", 1)
    add_para(doc, "测量游标用于在曲线上设置 A、B 两条垂直时间线，并计算统一时间差 ΔT 以及每条可见曲线的 A 值、B 值和 ΔY。")
    add_steps(doc, [
        "勾选“测量游标”。",
        "系统在当前 X 视窗约三分之一和三分之二位置显示 A、B 两个游标手柄。",
        "用鼠标拖动 A 或 B 手柄调整测量区间。",
        "观察顶部 ΔT 和图例行内 A/B/ΔY 读值。",
        "取消勾选“测量游标”可隐藏游标和测量读值。",
    ])
    add_para(doc, "测量游标的界面关系见图 10-1。缩放或平移后，A/B 保持原时间坐标；若游标超出当前视窗则暂时不可见，恢复到其时间范围后会重新出现。")
    add_figure(doc, MANUAL_IMAGES["measurement"], "A/B 测量游标读值示意图")
    add_note(doc, "读值规则", "A/B 测量值只选择每条曲线附近的真实采样点，不读取显示插值点。隐藏曲线后，该曲线的测量读值也会隐藏。")

    add_heading(doc, "11 实时跟随", 1)
    add_para(doc, "实时跟随用于观察正在增长的日志文件。系统会周期性读取新增内容并追加到当前曲线中。该功能适用于外部程序持续写入 ASC 或 CSV 日志的场景。")
    add_table(doc, ["操作", "说明"], [
        ["开始跟随", "启动文件尾部读取和曲线追加。"],
        ["暂停", "暂停自动跟随最新位置，但不停止读取新增数据。"],
        ["继续", "恢复自动跟随最新数据。"],
        ["停止", "停止跟随会话。"],
        ["窗口长度", "设置跟随时显示最近 10 秒、30 秒、60 秒、5 分钟或全部时间。日志累计时长小于窗口时显示实际完整范围。"],
        ["手动缩放/平移", "只暂停“自动跟随最新”，后台仍持续读取新增数据；点击“继续跟随最新”回到最新窗口。"],
    ], [4.0, 11.0], "实时跟随操作说明")
    add_para(doc, "实时跟随的状态变化见图 11-1。未启动时工具栏只显示紧凑入口；启动后才展开刷新频率、窗口长度和暂停/继续/停止控件。")
    add_figure(doc, MANUAL_IMAGES["follow"], "实时跟随状态流转图")
    add_note(doc, "限制", "实时跟随期间 Excel 导出被禁用；PNG 可以导出当前可见窗口，导出时系统会冻结一次绘图刷新。停止跟随后，Excel 使用完整已解析时间范围，而不是最后一个跟随窗口。文件被截断或替换时，系统停止跟随并提示重新开始。")

    add_heading(doc, "12 导出功能", 1)
    add_heading(doc, "12.1 PNG 导出", 2)
    add_para(doc, "PNG 导出用于保存当前可见曲线图像。可选择当前绘图区尺寸或 1920×1080。导出结果包含图表区域和底部紧凑图例，并保留当前可见曲线的颜色和线宽；隐藏曲线不会进入图片或图例，临时十字线和 A/B 测量线不会写入图片。若图例在目标宽度下无法完整放置，系统会阻止导出并提示先隐藏部分曲线。")
    add_heading(doc, "12.2 Excel 导出", 2)
    add_para(doc, "Excel 导出用于保存已解码信号的完整时间序列。主时间列取所有已选信号真实采样时间戳的并集；某信号在该时间没有真实样本但距上一真实样本不超过 2 秒时，写入保持上一帧的插值值。真实采样单元格使用浅绿色，插值单元格使用浅灰色，超过 2 秒或尚无前值时留空。")
    add_table(doc, ["项目", "PNG 导出", "Excel 导出"], [
        ["范围", "当前可见 X/Y 视图", "完整已解析时间范围"],
        ["曲线可见性", "只导出当前可见曲线", "导出所有已选信号，包括图例中隐藏的曲线"],
        ["线宽与颜色", "保留当前显示样式", "不影响数值数据"],
        ["真实值/插值", "按当前曲线显示效果绘制", "真实值浅绿、2 秒保持插值浅灰、无值留空"],
        ["工作表", "不适用", "“曲线数据”和“信号说明”，名称随界面语言变化"],
        ["实时跟随", "允许导出当前可见窗口", "跟随中禁用，停止后导出完整范围"],
    ], [3.0, 5.5, 6.5], "PNG 与 Excel 导出规则对照")
    add_note(doc, "Excel 行数限制", "单个 Sheet 最多 1,048,576 行。超过上限时系统阻止导出，不会自动拆分 Sheet 或改为 CSV。时间列显示到毫秒，超过 24 小时使用“1d 01:02:03.456”格式。")
    add_para(doc, "两种导出的内容差异见图 12-1。图中的 Excel 单元格底色与实际文件中的真实值/插值规则一致。")
    add_figure(doc, MANUAL_IMAGES["export"], "PNG 与 Excel 导出差异说明图")


def diagnostics_faq(doc: Document) -> None:
    add_heading(doc, "13 诊断信息说明", 1)
    add_table(doc, ["诊断项", "可能原因", "处理建议"], [
        ["CSV 模板匹配失败", "编码、分隔符、列名、时间格式或字段枚举值不匹配。", "打开匹配详情，查看候选模板的字段、原始值和出现次数。"],
        ["未知 ID 很多", "DBC 与日志不匹配，或日志包含非目标网络报文。", "确认 DBC 是否对应当前日志来源。"],
        ["解码失败", "数据长度不足、信号定义越界或 DBC 定义异常。", "检查 DBC 信号起始位、长度和报文 DLC。"],
        ["未出现信号", "已选信号所属报文未在日志中出现，或没有生成真实采样点。", "更换日志、DBC 或选择实际出现的信号。"],
        ["时间警告", "日志时间戳倒退或乱序。", "确认日志生成工具是否合并了多段数据。"],
        ["实时跟随无新数据", "文件未增长、写入程序停止或文件被替换。", "确认外部程序仍在写入同一日志文件。"],
    ], [3.5, 6.0, 5.5], "诊断信息处理说明")
    add_heading(doc, "14 常见问题", 1)
    faqs = [
        ("为什么 CSV 打开后不能直接生成曲线？", "CSV 文件没有统一标准，必须先通过模板识别时间、ID、DLC 和 Data 等字段。模板匹配通过后才能生成曲线。"),
        ("为什么 Excel 中既有浅绿色又有浅灰色单元格？", "浅绿色表示该时间点存在真实采样，浅灰色表示按最多 2 秒保持上一帧规则生成的插值。悬停、A/B 测量和统计仍只使用真实采样点。"),
        ("为什么放大前看不到真实采样点标记？", "视窗内真实点较多时，系统会隐藏点标记以减少遮挡；继续放大到可见点数较少时，真实点标记会自动显示。"),
        ("为什么隐藏曲线后信号仍处于已选状态？", "图例隐藏只改变当前曲线可见性；主窗口信号树的勾选状态决定下次生成和 Excel 导出的信号集合，两者用途不同。"),
        ("为什么某些信号显示“日志中未出现”？", "该信号所属报文在最新日志中没有出现，或该信号没有生成任何真实采样点。"),
        ("为什么多 Y 轴最多只能显示 4 根？", "过多物理 Y 轴会显著降低可读性，因此当前版本限制最多显示 4 根。"),
        ("为什么实时跟随时不能导出 Excel？", "实时跟随过程中数据仍在变化。为避免导出不完整或不一致的数据，系统在跟随期间禁用 Excel 导出。"),
        ("为什么切换语言后信号名没有变化？", "DBC 报文名、信号名、单位、文件名和用户模板名属于用户数据，系统只切换固定界面文本，不翻译这些原始内容。"),
    ]
    for question, answer in faqs:
        add_heading(doc, question, 2)
        add_para(doc, answer)

    add_heading(doc, "附录 A 术语解释", 1)
    add_table(doc, ["术语", "解释"], [
        ["DBC", "CAN 报文和信号定义文件。"],
        ["ASC", "常见 CAN 日志文本格式，Vector 工具链中使用较多。"],
        ["CSV 模板", "描述 CSV 日志列结构和解析规则的配置文件。"],
        ["真实采样点", "从日志帧解码得到的原始时间和值。"],
        ["显示插值", "按最多 2 秒保持上一帧规则生成的辅助值。统计和游标不使用插值；Excel 可导出插值并用浅灰色标识。"],
        ["刻度对齐", "将不同物理 Y 轴的指定刻度值显示在同一水平位置。"],
    ], [4.0, 11.0], "术语解释")

    add_heading(doc, "附录 B 操作验收检查清单", 1)
    add_bullets(doc, [
        "DBC、日志和 CSV 模板（如适用）的文件名与来源正确。",
        "CSV 模板匹配状态为通过，匹配详情中没有未处理的结构或字段错误。",
        "目标信号已勾选，生成摘要中的未知 ID、解码失败和未出现信号数量处于可接受范围。",
        "悬停值、A/B 测量值与真实采样点一致，长时间无数据处按 2 秒规则断开。",
        "多 Y 轴、刻度对齐、线宽和曲线可见性符合分析目的。",
        "PNG 导出内容与当前可见视图一致；Excel 中真实值、插值和空值颜色规则正确。",
        "实时跟随测试时，手动缩放只暂停跟随最新，停止后 Excel 仍覆盖完整已解析范围。",
    ])


def build() -> None:
    global MANUAL_IMAGES
    MANUAL_IMAGES = generate_manual_images()
    generated_images = {path.resolve() for path in MANUAL_IMAGES.values()}
    for existing_image in IMAGE_DIR.glob("*.png"):
        if existing_image.resolve() not in generated_images:
            existing_image.unlink()
    doc = Document()
    style_document(doc)
    cover(doc)
    revision_record(doc)
    add_heading(doc, "目录", 1, numbered=False)
    add_toc(doc)
    doc.add_page_break()
    reset_heading_counters()
    overview(doc)
    environment(doc)
    main_window(doc)
    dbc_section(doc)
    log_section(doc)
    csv_template_section(doc)
    generation_section(doc)
    chart_section(doc)
    y_axis_section(doc)
    cursor_follow_export_section(doc)
    diagnostics_faq(doc)
    normalize_document_fonts(doc)
    try:
        doc.save(OUTPUT)
        print(OUTPUT)
    except PermissionError:
        doc.save(FALLBACK_OUTPUT)
        print(FALLBACK_OUTPUT)


if __name__ == "__main__":
    build()
