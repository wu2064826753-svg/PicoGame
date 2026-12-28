"""Fetch PICO trial logs over USB and create one XLSX per CSV using Python 3."""
import argparse
import csv
import json
import os
from datetime import datetime
from pathlib import Path
import shutil
import subprocess
from xml.sax.saxutils import escape
from zipfile import ZipFile, ZIP_DEFLATED

REMOTE = "/sdcard/Android/data/com.abias.picogame/files/ExperimentData"
ROOT = Path(__file__).resolve().parents[1]
SHEET = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
TEXT_FIELDS = {"TimeUTC", "Series", "LeftImage", "RightImage", "Target", "RESP", "RTOrigin"}
FIELDS = {key: (label, source, note) for key, label, source, note in
          json.loads(Path(__file__).with_name("trial_fields.json").read_text(encoding="utf-8"))}
LOCALIZED = "中文表头"


def relationships(kind, *targets):
    links = "".join(f'<Relationship Id="rId{i}" Type="{REL}/{kind}" Target="{target}"/>'
                    for i, target in enumerate(targets, 1))
    return ('<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            f'{links}</Relationships>')


def field_guide(header):
    data = [["中文表头", "原始字段", "数据来源", "记录方式与判定规则"]]
    for field in header:
        label, source, note = FIELDS[field]
        if "RTOrigin" in header:
            if field == "RT_ms":
                note = "首次检测到躯干中心无遮挡时记下起点。首次受理作答的游戏实时时钟读数减去起点，乘以 1000 得到毫秒数。未作答留空。"
            elif field == "TargetLimit_ms":
                note = "从躯干中心首次可见开始计算作答时限。等待开门不占用作答时间。首次受理作答时即确定 RT。"
            elif field == "RESP":
                note = "仅在躯干中心首次可见后的作答窗口内受理左右扳机输入。Left 为左，Right 为右，None 为未作答。重复按键不改写首次选择。"
        data.append([label, field, source, note])
    xml = [f'<worksheet xmlns="{SHEET}"><cols>']
    for i, width in enumerate((34, 21, 38, 88), 1):
        xml.append(f'<col min="{i}" max="{i}" width="{width}" customWidth="1"/>')
    xml.append('</cols><sheetData>')
    for n, row in enumerate(data, 1):
        xml.append(f'<row r="{n}" ht="56" customHeight="1">')
        for i, value in enumerate(row):
            xml.append(f'<c r="{chr(65+i)}{n}" s="1" t="inlineStr"><is><t>{escape(value)}</t></is></c>')
        xml.append('</row>')
    return "".join(xml) + '</sheetData></worksheet>'


def convert(path):
    with path.open(encoding="utf-8-sig", newline="") as src:
        header, *rows = csv.reader(src, strict=True)
    if not rows or not {"Trial", "RT_ms", "RESP", "ACC", "Timeout"} <= set(header):
        raise ValueError(f"Missing trial data in {path}")
    if set(header) not in (set(FIELDS), set(FIELDS) - {"RTOrigin"}) or len(header) != len(set(header)):
        raise ValueError(f"Unexpected experiment columns in {path}")
    labels = [FIELDS[field][0] for field in header]
    sheet = [f'<worksheet xmlns="{SHEET}"><sheetViews><sheetView workbookViewId="0">'
             '<pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/>'
             '</sheetView></sheetViews><cols>']
    for i, field in enumerate(header, 1):
        width = 30 if field == "TimeUTC" else 38 if field.endswith("Image") else max(14, len(labels[i-1])*2+5)
        sheet.append(f'<col min="{i}" max="{i}" width="{width}" customWidth="1"/>')
    sheet.append('</cols><sheetData>')
    for n, row in enumerate([labels] + rows, 1):
        if len(row) != len(header):
            raise ValueError(f"Incomplete row {n} in {path}")
        sheet.append(f'<row r="{n}">')
        for i, value in enumerate(row):
            ref = f"{chr(65 + i)}{n}"
            if n == 1 or header[i] in TEXT_FIELDS:
                sheet.append(f'<c r="{ref}" t="inlineStr"><is><t>{escape(value)}</t></is></c>')
            elif value:
                sheet.append(f'<c r="{ref}"><v>{float(value)}</v></c>')
        sheet.append('</row>')
    sheet.append(f'</sheetData><autoFilter ref="A1:{chr(64+len(header))}{len(rows)+1}"/></worksheet>')
    with ZipFile(path.with_suffix(".xlsx"), "w", ZIP_DEFLATED) as book:
        book.writestr("[Content_Types].xml", """
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="xml" ContentType="application/xml"/>
<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
<Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
</Types>""")
        book.writestr("_rels/.rels", relationships("officeDocument", "xl/workbook.xml"))
        book.writestr("xl/workbook.xml", f'<workbook xmlns="{SHEET}" xmlns:r="{REL}">'
                      '<sheets><sheet name="实验数据" sheetId="1" r:id="rId1"/>'
                      '<sheet name="数据来源" sheetId="2" r:id="rId2"/></sheets></workbook>')
        rels = relationships("worksheet", "worksheets/sheet1.xml", "worksheets/sheet2.xml")
        book.writestr("xl/_rels/workbook.xml.rels", rels.replace("</Relationships>",
                      f'<Relationship Id="rId3" Type="{REL}/styles" Target="styles.xml"/></Relationships>'))
        book.writestr("xl/styles.xml", f'<styleSheet xmlns="{SHEET}">'
                      '<fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts>'
                      '<fills count="2"><fill><patternFill patternType="none"/></fill>'
                      '<fill><patternFill patternType="gray125"/></fill></fills>'
                      '<borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs>'
                      '<cellXfs count="2"><xf xfId="0"/><xf xfId="0" applyAlignment="1">'
                      '<alignment wrapText="1" vertical="center"/></xf></cellXfs>'
                      '<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>')
        book.writestr("xl/worksheets/sheet1.xml", "".join(sheet))
        book.writestr("xl/worksheets/sheet2.xml", field_guide(header))
    translated = path.parent / LOCALIZED
    translated.mkdir(exist_ok=True)
    with (translated / path.name).open("w", encoding="utf-8-sig", newline="") as dest:
        csv.writer(dest).writerows([labels] + rows)
    print(f"{path.stem}: {len(rows)} trials")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--local", type=Path, help="Convert CSV files already on the computer")
    args = parser.parse_args()
    folder = args.local
    if folder is None:
        sdk = Path(os.getenv("ANDROID_HOME") or os.getenv("ANDROID_SDK_ROOT") or "D:/DevTools/AndroidTool/SDK")
        adb = shutil.which("adb") or sdk / "platform-tools/adb.exe"
        folder = ROOT / "Saved/PicoExports" / datetime.now().strftime("%Y%m%d_%H%M%S_%f")
        folder.mkdir(parents=True)
        subprocess.run([adb, "pull", REMOTE + "/.", folder], check=True)
    files = sorted(p for p in folder.rglob("*.csv") if p.parent.name != LOCALIZED)
    if not files:
        raise SystemExit(f"No trial CSV files found in {folder}")
    errors = []
    for path in files:
        try:
            convert(path)
        except (ValueError, csv.Error, OSError) as error:
            errors.append(f"{path.name}: {error}")
    print("Saved:", folder.resolve())
    if os.name == "nt" and not args.local:
        os.startfile(folder.resolve())
    if errors:
        raise SystemExit("Failed to convert:\n" + "\n".join(errors))


if __name__ == "__main__":
    main()
