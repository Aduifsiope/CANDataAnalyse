from __future__ import annotations

import re
import sys
from collections import defaultdict
from pathlib import Path
from zipfile import ZipFile

from docx import Document
from docx.oxml.ns import qn


DOCUMENT = Path(__file__).with_name("CANDataAnalyse 用户操作说明书.docx")
CAPTION_PATTERN = re.compile(r"^(图|表)\s+(\d+)-(\d+)\s+(.+)$")
EXPECTED_PHRASES = [
    "浅绿色表示该时间点存在真实采样",
    "浅灰色表示按最多 2 秒保持上一帧规则生成的插值",
    "Templates 目录",
    "线宽按钮",
    "语言 / Language",
    "拖拽导入",
]
FORBIDDEN_PHRASES = [
    "Excel 使用真实采样点，不导出显示插值",
    "Excel 导出均以真实采样点为依据",
    "Excel 导出的是真实采样点",
    "图 6-2 CSV 模板编辑器文字示意",
]


def paragraph_text(element) -> str:
    return "".join(element.itertext()).strip()


def is_drawing_paragraph(element) -> bool:
    return element.tag == qn("w:p") and element.find(".//" + qn("w:drawing")) is not None


def audit() -> list[str]:
    errors: list[str] = []
    document = Document(DOCUMENT)
    body = list(document._element.body)
    captions: list[tuple[str, int, int, str]] = []
    sequences: dict[tuple[str, int], list[int]] = defaultdict(list)

    for index, element in enumerate(body):
        if element.tag != qn("w:p"):
            continue
        style = element.find("./" + qn("w:pPr") + "/" + qn("w:pStyle"))
        if style is None or style.get(qn("w:val")) != "Caption":
            continue
        text = paragraph_text(element)
        match = CAPTION_PATTERN.match(text)
        if not match:
            continue
        kind, chapter, number, title = match.groups()
        chapter_number = int(chapter)
        sequence_number = int(number)
        captions.append((kind, chapter_number, sequence_number, title))
        sequences[(kind, chapter_number)].append(sequence_number)

        if kind == "图":
            previous = next(
                (
                    candidate
                    for candidate in reversed(body[:index])
                    if paragraph_text(candidate) or is_drawing_paragraph(candidate)
                ),
                None,
            )
            if previous is None or not is_drawing_paragraph(previous):
                errors.append(f"{text} 前一个有效对象不是图片。")
        else:
            following = next(
                (candidate for candidate in body[index + 1 :] if paragraph_text(candidate) or candidate.tag == qn("w:tbl")),
                None,
            )
            if following is None or following.tag != qn("w:tbl"):
                errors.append(f"{text} 后一个有效对象不是表格。")

    if len(captions) != len(set(captions)):
        errors.append("存在重复图题或表题。")
    for key, numbers in sequences.items():
        expected = list(range(1, len(numbers) + 1))
        if numbers != expected:
            errors.append(f"{key[0]} {key[1]} 章编号不连续：{numbers}。")

    previous_level = 0
    for paragraph in document.paragraphs:
        style_name = paragraph.style.name if paragraph.style is not None else ""
        match = re.fullmatch(r"Heading (\d+)", style_name)
        if not match:
            continue
        level = int(match.group(1))
        if previous_level and level > previous_level + 1:
            errors.append(f"标题层级跳跃：{paragraph.text}")
        previous_level = level

    for table_index, table in enumerate(document.tables, start=1):
        first_row_properties = table.rows[0]._tr.get_or_add_trPr()
        if first_row_properties.find(qn("w:tblHeader")) is None:
            errors.append(f"第 {table_index} 个表格未设置重复表头。")

    text_parts = [paragraph.text for paragraph in document.paragraphs]
    for table in document.tables:
        for row in table.rows:
            for cell in row.cells:
                text_parts.extend(paragraph.text for paragraph in cell.paragraphs)
    full_text = "\n".join(text_parts)
    for phrase in EXPECTED_PHRASES:
        if phrase not in full_text:
            errors.append(f"缺少关键说明：{phrase}")
    for phrase in FORBIDDEN_PHRASES:
        if phrase in full_text:
            errors.append(f"仍含旧版错误说明：{phrase}")

    with ZipFile(DOCUMENT) as archive:
        xml = archive.read("word/document.xml").decode("utf-8")
        doc_pr_tags = re.findall(r"<wp:docPr\b[^>]+>", xml)
        if len(doc_pr_tags) != 8:
            errors.append(f"图片数量应为 8，实际为 {len(doc_pr_tags)}。")
        for index, tag in enumerate(doc_pr_tags, start=1):
            if 'title=""' in tag or 'descr=""' in tag:
                errors.append(f"第 {index} 张图片缺少替代文字。")
            if "title=" not in tag or "descr=" not in tag:
                errors.append(f"第 {index} 张图片的替代文字属性不完整。")

    section = document.sections[0]
    if round(section.page_width.cm, 1) != 21.0 or round(section.page_height.cm, 1) != 29.7:
        errors.append("页面尺寸不是 A4 纵向。")

    return errors


if __name__ == "__main__":
    findings = audit()
    if findings:
        for finding in findings:
            print(f"ERROR: {finding}")
        sys.exit(1)
    print("PASS: 图表关系、编号、标题层级、表头、图片替代文字和关键业务口径均通过。")
