"""Build a searchable CJK PDF directly from the canonical manual source."""
from __future__ import annotations
import argparse, re
from html import escape
from pathlib import Path
from PIL import Image as PILImage
from reportlab.lib import colors
from reportlab.lib.enums import TA_CENTER
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.units import cm
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import BaseDocTemplate, Frame, PageTemplate, Paragraph, Spacer, PageBreak, LongTable, TableStyle, Image, KeepTogether
from reportlab.platypus.tableofcontents import TableOfContents
from build_manual import parse_front_matter, is_table_row, split_row

HERE=Path(__file__).resolve().parent
GREEN=colors.HexColor('#14532d')
WIDTH=A4[0]-4.8*cm
SYMBOLS=set()

def inline(text):
    text=escape(text)
    text=re.sub(r'`([^`]+)`',r'<font color="#374151">\1</font>',text)
    text=re.sub(r'\*\*([^*]+)\*\*',r'<b>\1</b>',text)
    text=re.sub(r'\[([^\]]+)\]\(([^)]+)\)',lambda m:f'<a href="{m[2]}" color="#14532d">{m[1]}</a>' if m[2].startswith(('https://','http://')) else m[1],text)
    for char in SYMBOLS:text=text.replace(char,f'<font name="ManualSymbols">{char}</font>')
    return text

class Manual(BaseDocTemplate):
    def afterFlowable(self, flowable):
        if isinstance(flowable,Paragraph) and flowable.style.name.startswith('Heading'):
            level=int(flowable.style.name[-1])-1
            key=f'h{self.seq.nextf("heading")}'
            self.canv.bookmarkPage(key)
            self.canv.addOutlineEntry(flowable.getPlainText(),key,level,False)
            if level<=2:self.notify('TOCEntry',(level,flowable.getPlainText(),self.page,key))

def build(version):
    global SYMBOLS
    pdfmetrics.registerFont(TTFont('ManualBody','C:/Windows/Fonts/msyh.ttc',subfontIndex=0))
    pdfmetrics.registerFont(TTFont('ManualBold','C:/Windows/Fonts/msyhbd.ttc',subfontIndex=0))
    pdfmetrics.registerFontFamily('ManualBody',normal='ManualBody',bold='ManualBold',italic='ManualBody',boldItalic='ManualBold')
    text=(HERE/'manual.md').read_text(encoding='utf-8');meta,body=parse_front_matter(text)
    full_width_images={name.strip() for name in meta.get('full_width_images','').split(',') if name.strip()}
    symbols=TTFont('ManualSymbols','C:/Windows/Fonts/seguisym.ttf');pdfmetrics.registerFont(symbols)
    pdfmetrics.registerFontFamily('ManualSymbols',normal='ManualSymbols',bold='ManualSymbols',italic='ManualSymbols',boldItalic='ManualSymbols')
    cmap=pdfmetrics.getFont('ManualBody').face.charToGlyph
    SYMBOLS={c for c in text if ord(c)>32 and ord(c) not in cmap}
    missing={c for c in SYMBOLS if ord(c) not in symbols.face.charToGlyph}
    if missing:raise ValueError('Missing glyphs: '+repr(missing))
    if meta['version'].lower()!=version.lower():raise ValueError('Requested version does not match the canonical source; historical PDFs are preserved.')
    style=ParagraphStyle('Body',fontName='ManualBody',fontSize=10.5,leading=17,spaceAfter=6,wordWrap='CJK',textColor=colors.HexColor('#1f2937'))
    caption=ParagraphStyle('Caption',parent=style,fontSize=9,leading=14,alignment=TA_CENTER,textColor=colors.HexColor('#6b7280'),spaceAfter=10)
    table_style=ParagraphStyle('Cell',parent=style,fontSize=8.5,leading=13,spaceAfter=0)
    headings=[ParagraphStyle(f'Heading{i}',parent=style,fontName='ManualBold',fontSize=size,leading=size*1.5,spaceBefore=12,spaceAfter=8,keepWithNext=True,textColor=GREEN if i<3 else colors.HexColor('#1f2937')) for i,size in enumerate([22,15.5,13,11.5],1)]
    output=HERE/f'街商汇-系统用户操作手册-{version}.pdf'
    doc=Manual(str(output),pagesize=A4,leftMargin=2.4*cm,rightMargin=2.4*cm,topMargin=2.2*cm,bottomMargin=2*cm,title=meta['title'],author='街商汇项目组')
    def page(canvas,document):
        if document.page>1:
            canvas.setFont('ManualBody',8);canvas.setFillColor(colors.HexColor('#6b7280'))
            canvas.drawString(2.4*cm,A4[1]-1.25*cm,'街商汇系统用户操作手册')
            canvas.drawRightString(A4[0]-2.4*cm,A4[1]-1.25*cm,version.upper())
            canvas.drawCentredString(A4[0]/2,1.1*cm,str(document.page))
    doc.addPageTemplates(PageTemplate(id='manual',frames=[Frame(doc.leftMargin,doc.bottomMargin,doc.width,doc.height,leftPadding=0,rightPadding=0,topPadding=0,bottomPadding=0)],onPage=page))
    story=[Spacer(1,3.2*cm)]
    logo=HERE.parents[1]/'src/WebApp/wwwroot/favicon.png'
    story += [Image(str(logo),width=2*cm,height=2*cm),Spacer(1,1*cm),Paragraph('街商汇系统用户操作手册',ParagraphStyle('Title',parent=style,fontName='ManualBold',fontSize=25,leading=40,alignment=TA_CENTER,textColor=colors.black)),Spacer(1,.6*cm),Paragraph('概述　平台部分　商家部分　客户部分',ParagraphStyle('Subtitle',parent=style,alignment=TA_CENTER)),Spacer(1,2*cm),Paragraph(meta['version']+'　'+meta['date'],ParagraphStyle('Edition',parent=style,alignment=TA_CENTER)),PageBreak()]
    toc=TableOfContents();toc.levelStyles=[ParagraphStyle(f'TOC{i}',parent=style,fontSize=10.5 if i<2 else 9,leading=15,leftIndent=i*12,firstLineIndent=0,spaceBefore=3) for i in range(3)]
    story += [Paragraph('目录',ParagraphStyle('ContentsTitle',parent=headings[1])),toc,PageBreak()]
    lines=body.splitlines();i=0
    while i<len(lines):
        s=lines[i].strip();i+=1
        if not s or s=='---' or s.startswith('<!--'):continue
        if s.startswith('```'):
            code=[]
            while i<len(lines) and not lines[i].strip().startswith('```'):code.append(lines[i]);i+=1
            i+=1;story.append(Paragraph('<br/>'.join(escape(x) or ' ' for x in code),ParagraphStyle('Code',parent=style,fontSize=9,leading=14,leftIndent=10,spaceBefore=5,spaceAfter=8)));continue
        image=re.fullmatch(r'!\[([^\]]+)\]\(([^)]+)\)',s)
        if image:
            path=(HERE/image[2]).resolve()
            if not path.is_relative_to(HERE):raise ValueError('Image outside manual')
            with PILImage.open(path) as im:w,h=im.size
            target_w=min(WIDTH,8.2*cm if h>w and image[2] not in full_width_images else WIDTH);target_h=target_w*h/w
            if target_h>17.5*cm:target_w*=17.5*cm/target_h;target_h=17.5*cm
            story.append(KeepTogether([Spacer(1,8),Image(str(path),width=target_w,height=target_h),Spacer(1,5),Paragraph(inline(image[1]),caption)]));continue
        heading=re.match(r'^(#{1,4})\s+(.*)$',s)
        if heading:
            level=len(heading[1]);story.append(Paragraph(inline(heading[2]),headings[level-1]));continue
        if is_table_row(s):
            rows=[split_row(s)]
            while i<len(lines) and is_table_row(lines[i]):
                if not re.fullmatch(r'\|[\s\-:|]+\|',lines[i].strip()):rows.append(split_row(lines[i]))
                i+=1
            count=max(map(len,rows));rows=[row+['']*(count-len(row)) for row in rows]
            weights=[max(3,min(22,max(len(re.sub(r'[`*]','',row[col])) for row in rows))) for col in range(count)]
            widths=[WIDTH*w/sum(weights) for w in weights]
            content=[[Paragraph(inline(cell),table_style) for cell in row] for row in rows]
            table=LongTable(content,colWidths=widths,repeatRows=1,hAlign='LEFT',splitByRow=1,splitInRow=1)
            table.setStyle(TableStyle([('VALIGN',(0,0),(-1,-1),'TOP'),('BACKGROUND',(0,0),(-1,0),colors.HexColor('#eef5f0')),('LINEBELOW',(0,0),(-1,0),.6,colors.HexColor('#b8c9be')),('LINEBELOW',(0,1),(-1,-1),.25,colors.HexColor('#e5e7eb')),('LEFTPADDING',(0,0),(-1,-1),5),('RIGHTPADDING',(0,0),(-1,-1),5),('TOPPADDING',(0,0),(-1,-1),6),('BOTTOMPADDING',(0,0),(-1,-1),6)]))
            story += [table,Spacer(1,8)];continue
        if s.startswith('>'):s=s[1:].strip()
        listing=re.match(r'^(\d+\.|-)\s+(.*)',s)
        if listing:
            bullet='•' if listing[1]=='-' else listing[1]
            pstyle=ParagraphStyle('List',parent=style,leftIndent=16,firstLineIndent=0,bulletIndent=0)
            story.append(Paragraph(inline(listing[2]),pstyle,bulletText=bullet))
        else:story.append(Paragraph(inline(s),style))
    # Keep the final revision note and closing information together.
    last_section=max(i for i,item in enumerate(story) if isinstance(item,Paragraph) and item.style.name in ('Heading1','Heading2'))
    story[last_section:]=[KeepTogether(story[last_section:])]
    doc.multiBuild(story)
    print(output)

if __name__=='__main__':
    parser=argparse.ArgumentParser();parser.add_argument('--version',default='v1.18');build(parser.parse_args().version)
