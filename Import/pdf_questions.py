"""Extract numbered exam questions and positioned images from text-based PDFs."""
import argparse
import base64
import json
import re
import sys

import pymupdf

QUESTION = re.compile(r"^QUESTION\s+(\d+)\s*[:.]?\s*(.*)$", re.I)
CHOICE = re.compile(r"^([A-H])[.)]\s*(.*)$")
ANSWER = re.compile(r"^(?:correct\s+)?answers?\s*:\s*(.*)$", re.I)
EXPLANATION = re.compile(r"^explanation\s*(?:/\s*reference)?\s*:?\s*(.*)$", re.I)


SET_HEADER = re.compile(
    r"^(?:Domain\s+\d+(?:\.\d+)?\s*:\s*\S.*|"
    r"Practice\s+(?:Test|Exam)\s+\d+(?:\s*[:\u2013\u2014-]\s*\S.*)?|"
    r"Exam\s+(?:[A-Z]|\d+)|"
    r"Chapter\s+\d+(?:\.0)?(?:\s*[-.:\u2013\u2014]\s*|\s+)(?!to\s)\S.*)$", re.I)
SET_CONTENTS = re.compile(r"^Chapter\s+\d+\s+(?:to|through)\s+\d+\b", re.I)
CHAPTER_TITLE_WITHOUT_SEPARATOR = re.compile(r"^Chapter\s+\d+(?:\.0)?\s+[^-.:\u2013\u2014\s]", re.I)


def set_heading(line):
    spans = [span for span in line["spans"] if span["text"].strip()]
    text = " ".join("".join(span["text"] for span in line["spans"]).split())
    if len(text) >= 120 or not SET_HEADER.fullmatch(text) or SET_CONTENTS.match(text):
        return None
    if CHAPTER_TITLE_WITHOUT_SEPARATOR.match(text) and not all(
            span["flags"] & pymupdf.TEXT_FONT_BOLD for span in spans):
        return None
    return text

def objective_catalog(path):
    row = re.compile(r"^\d+\.\s*(\d+)\.(\d+)\s+(.+)$")
    domains = {}
    objectives = {}
    with pymupdf.open(path) as document:
        for page in document:
            lines = page.get_text(sort=True).splitlines()
            for line in lines:
                if QUESTION.fullmatch(line.strip()):
                    return {
                        "sections": list(domains.values()),
                        "objectives": [dict(code=code, title=title, section=domains[domain])
                                       for code, (domain, title) in objectives.items() if domain in domains],
                    }
                match = row.fullmatch(line.strip())
                if match:
                    domain, number, title = match.groups()
                    code = f"{domain}.{number}"
                    if number == "0":
                        domains[domain] = f"{code} {title.strip()}"
                    else:
                        objectives[code] = (domain, title.strip())
    return {"sections": [], "objectives": []}


NUMBERED_QUESTION = re.compile(r"^(\d+)\.\s+(.+)$")
TEST_HEADING = re.compile(r"^Practice\s+(?:Test|Exam)\s+(\d+)(?:\s*[:–—-]\s*\S.*)?$", re.I)
KEY_HEADING = re.compile(r"^(?:Answer and Learning Review|Answer Key|Answers and Explanations)$", re.I)
KEY_ENTRY = re.compile(r"(?:^|\|)[ \t]*(\d+)\s*[-–—]\s*", re.M)
KEY_LETTERS = re.compile(r"[A-H](?:\s*[,/]\s*[A-H])*", re.I)


def separate_answer_key(document):
    first_key_page = None
    groups = {}
    active = None
    for page in document:
        for line in map(str.strip, page.get_text(sort=True).splitlines()):
            if KEY_HEADING.fullmatch(line):
                if first_key_page is None:
                    first_key_page = page.number
                continue
            if first_key_page is None:
                continue
            if re.fullmatch(r"Chapter\s+\d+", line, re.I):
                keys = parse_key_groups(groups)
                if keys:
                    return first_key_page, keys
                first_key_page, groups, active = None, {}, None
                continue
            match = TEST_HEADING.fullmatch(line)
            if match:
                active = groups.setdefault(int(match[1]), (page.number + 1, []))
            elif active is not None:
                active[1].append(line)
    return first_key_page, parse_key_groups(groups)


def parse_key_groups(groups):
    result = {}
    for test, (page, lines) in groups.items():
        text = "\n".join(lines)
        entries = {}
        matches = list(KEY_ENTRY.finditer(text))
        for i, match in enumerate(matches):
            end = matches[i + 1].start() if i + 1 < len(matches) else len(text)
            value = " ".join(text[match.end():end].strip(" |\n").split())
            if value:
                entries[int(match[1])] = (value, page)
        if entries:
            result[test] = entries
    return result


def extract(path, first=1, last=None):
    questions = []
    current = None
    section = "stem"
    choice = None
    heading = None
    requested_first = first
    next_question_number = 1
    with pymupdf.open(path) as document:
        key_page, separate_keys = separate_answer_key(document)
        test_starts = {}
        if separate_keys:
            for index in range(key_page):
                lines = document[index].get_text(sort=True).splitlines()
                title = next((line.strip() for line in lines if TEST_HEADING.fullmatch(line.strip())), None)
                if title and any(re.match(r"^1\.\s+\S", line.strip()) for line in lines):
                    test_starts[index] = title
            if test_starts:
                prior = [index for index in test_starts if index < first]
                first = (max(prior) if prior else min(test_starts)) + 1
        for index in range(min(first - 1, len(document)) - 1, -1, -1):
            lines = (line for block in document[index].get_text("dict", sort=True)["blocks"]
                     for line in block.get("lines", []))
            candidates = (set_heading(line) for line in reversed(list(lines)))
            heading = next((candidate for candidate in candidates if candidate), None)
            if heading is not None:
                break
        last = len(document) if last is None else min(len(document), last)
        if separate_keys:
            last = min(last, key_page)
        for index in range(first - 1, last):
            page = document[index]
            page_number = index + 1
            blocks = page.get_text("dict", sort=True)["blocks"]
            # Text extraction may omit images whose original bounds cross the page edge.
            # Recover their embedded pixels so the visible clipping does not cut off choices.
            for info in page.get_image_info(xrefs=True):
                bounds = pymupdf.Rect(info["bbox"])
                if not info["xref"] or page.rect.contains(bounds) or not bounds.intersects(page.rect):
                    continue
                blocks = [block for block in blocks if not (
                    block["type"] == 1 and
                    (pymupdf.Rect(block["bbox"]) & page.rect) == (bounds & page.rect))]
                blocks.append({"type": 1, "bbox": info["bbox"], "xref": info["xref"]})
            blocks.sort(key=lambda block: (block["bbox"][1], block["bbox"][0]))
            for block in blocks:
                if block["type"] == 1:
                    if current is None:
                        continue
                    region = pymupdf.Rect(block["bbox"]) & page.rect
                    if min(region.width, region.height) < 8:
                        continue
                    # Render the visible image bounds, preserving masks and page transforms.
                    if "xref" in block:
                        image = pymupdf.Pixmap(document, block["xref"])
                        if image.colorspace is not None and image.colorspace.n > 3:
                            image = pymupdf.Pixmap(pymupdf.csRGB, image)
                        png = image.tobytes("png")
                    else:
                        scale = min(2, 1400 / max(region.width, region.height))
                        png = page.get_pixmap(matrix=pymupdf.Matrix(scale, scale), clip=region).tobytes("png")
                    part = {"image": base64.b64encode(png).decode("ascii"), "page": page_number}
                    target = choice if section == "choice" else current[section]
                    target.append(part)
                    current["endPage"] = page_number
                    continue
                for line in block.get("lines", []):
                    text = "".join(span["text"] for span in line["spans"]).strip()
                    if not text or text.lower() == "vcehome" or re.fullmatch(r"page\s+\d+(?:\s+of\s+\d+)?", text, re.I):
                        continue
                    if (new_heading := set_heading(line)) is not None:
                        if not test_starts or test_starts.get(index) == new_heading:
                            heading = new_heading
                            current = None
                            next_question_number = 1
                            continue
                    match = QUESTION.fullmatch(text)
                    if match is None and test_starts and TEST_HEADING.fullmatch(heading or ""):
                        candidate = NUMBERED_QUESTION.fullmatch(text)
                        if candidate and int(candidate[1]) == next_question_number:
                            match = candidate
                            next_question_number += 1
                    if match:
                        current = {"number": int(match[1]), "page": page_number, "endPage": page_number,
                                   "stem": [], "choices": {}, "answer": [], "explanation": [],
                                   "correct": [], "warnings": [], "practiceSet": heading, "section": ""}
                        questions.append(current)
                        section = "stem"
                        text = match[2]
                    if current is None or not text:
                        continue
                    current["endPage"] = page_number
                    match = ANSWER.fullmatch(text)
                    if match and (section != "stem" or text.lower().startswith("correct")):
                        section = "answer"
                        value = match[1].strip()
                        if re.fullmatch(r"[A-H](?:[\s,;/]*[A-H])*", value, re.I):
                            current["correct"] = list(dict.fromkeys(re.findall("[A-H]", value.upper())))
                            continue
                        text = value
                    elif text.lower().startswith("section:"):
                        current["section"] = text.split(":", 1)[1].strip()
                        continue
                    elif (match := EXPLANATION.fullmatch(text)) and section in ("answer", "explanation"):
                        section = "explanation"
                        text = match[1]
                    elif section in ("stem", "choice") and (match := CHOICE.fullmatch(text)):
                        expected = chr(ord("A") + len(current["choices"]))
                        if match[1] == expected:
                            section = "choice"
                            choice = current["choices"].setdefault(match[1], [])
                            text = match[2]
                    if text:
                        target = choice if section == "choice" else current[section]
                        target.append({"text": text, "page": page_number})

    for item in questions:
        test = TEST_HEADING.fullmatch(item["practiceSet"] or "")
        if test and not item["correct"]:
            entry = separate_keys.get(int(test[1]), {}).get(item["number"])
            if entry:
                value, page = entry
                letters = re.findall(r"[A-H]", value.upper()) if KEY_LETTERS.fullmatch(value) else []
                if letters and all(letter in item["choices"] for letter in letters):
                    item["correct"] = letters
                else:
                    item["answer"].append({"text": value, "page": page})
                    item["warnings"].append("Separate answer key entry needs manual grading or review.")
        if not item["choices"]:
            item["warnings"].append("Manual response. Review the source solution.")
        elif not item["correct"] or any(letter not in item["choices"] for letter in item["correct"]):
            item["warnings"].append("Answer letters need review.")
        if any(opt for opt in item["choices"].values() if any("image" in part for part in opt)):
            item["warnings"].append("Verify which choice owns each image.")
        if any("image" in part for part in item["answer"]):
            item["warnings"].append("Solution image is included in answer review.")
    return [item for item in questions if item["page"] >= requested_first]


SECTION_OBJECTIVE = re.compile(r"^(\d+\.\d+)\s+(.+)$")


def add_question_objectives(result):
    sections = dict.fromkeys(result["sections"])
    domains = {}
    for section in sections:
        label = SECTION_OBJECTIVE.fullmatch(section)
        if label and label[1].endswith(".0"):
            domains[label[1].split(".")[0]] = section

    # Keep catalog descriptions and section assignments when a code is already provided.
    known_codes = {objective["code"] for objective in result["objectives"]}
    labels = {}
    for question in result["questions"]:
        label = " ".join(question["section"].split())
        match = SECTION_OBJECTIVE.fullmatch(label)
        if match:
            code, title = match.groups()
            labels.setdefault(code, (label, title))
            if code.endswith(".0"):
                domains.setdefault(code.split(".")[0], label)

    for code, (label, title) in labels.items():
        if code in known_codes:
            continue
        section = domains.get(code.split(".")[0], label)
        sections.setdefault(section, None)
        result["objectives"].append(dict(code=code, title=title, section=section))
    result["sections"] = list(sections)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("pdf")
    parser.add_argument("first", type=int)
    parser.add_argument("last", type=int)
    args = parser.parse_args()
    result = objective_catalog(args.pdf)
    result["questions"] = extract(args.pdf, args.first, args.last or None)
    add_question_objectives(result)
    json.dump(result, sys.stdout, ensure_ascii=True)


if __name__ == "__main__":
    main()
