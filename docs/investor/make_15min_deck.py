#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Create the 15-minute cut from the full 18-slide deck."""
from pathlib import Path

from pptx import Presentation

HERE = Path(__file__).resolve().parent
SRC = HERE / "街商汇-投资人路演-v1.0.pptx"
DST = HERE / "街商汇-投资人路演-15分钟-v1.0.pptx"


def build():
    prs = Presentation(str(SRC))
    slide = prs.slides[0]
    for shape in slide.shapes:
        if not shape.has_text_frame:
            continue
        for paragraph in shape.text_frame.paragraphs:
            for run in paragraph.runs:
                if "INVESTOR DECK" in run.text:
                    run.text = run.text.replace("INVESTOR DECK", "15-MINUTE DECK")
                if "内部讨论稿" in run.text:
                    run.text = run.text.replace("内部讨论稿", "15 分钟完整版")

    prs.core_properties.title = "街商汇 · 投资人路演（15 分钟完整版）"
    prs.core_properties.subject = "本地商业的数字街道"
    prs.core_properties.comments = "15 分钟完整版；财务数据为模型测算，不构成投资承诺。"
    prs.save(str(DST))
    print(DST)


if __name__ == "__main__":
    build()
