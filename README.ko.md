<div align="center">

<img src="src/TranslateAssistant.Desktop/Assets/AppIcon.png" width="96" height="96" alt="TranslateAssistant" />

# TranslateAssistant

**PDF 열람, 듀얼 엔진 로컬 OCR 교정, 문서 조판, 용어 관리, 멀티 프로바이더 AI 번역을 하나로 통합한 크로스 플랫폼 데스크톱 워크벤치.**

[English](README.md) | [简体中文](README.zh-CN.md) | [日本語](README.ja.md) | **한국어**

[![Release](https://img.shields.io/github/v/release/PraySoftware/TranslateAssistant?style=flat-square&label=Release)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Downloads](https://img.shields.io/github/downloads/PraySoftware/TranslateAssistant/total?style=flat-square&label=Downloads)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux-4a5568?style=flat-square)](#다운로드-및-첫-실행)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12-8b44ac?style=flat-square)](https://avaloniaui.net/)
[![License](https://img.shields.io/github/license/PraySoftware/TranslateAssistant?style=flat-square&label=License)](LICENSE)

</div>

---

## 개요

TranslateAssistant는 스캔 PDF와 텍스트 기반 PDF의 열람, OCR 교정, 번역, 문서 조판을 한 번에 처리할 수 있는 크로스 플랫폼 데스크톱 워크벤치입니다. 로컬 환경에서 두 개의 OCR 엔진을 병렬 실행해 인식 차이를 빨간 테두리로 표시하고, PDF 페이지 영역과 편집 가능한 문장 개요를 양방향으로 연동합니다. 원본 PDF와 분할 연동되는 내장 문서 조판 작업 공간(리플로우 EPUB 3 및 페이지 PDF 내보내기 지원)을 비롯해 오프라인 사전(한·중·일·영), 우선순위 기반 멀티 AI 서비스, 일괄 처리를 지원하는 Pi Agent, 6개 뷰 언어 분석, 프로젝트 전역 용어 작업대, 내장 Git 협업을 통합하며, 원본 PDF와 모든 작업 데이터를 휴대 가능한 `.taproj` 파일 하나로 저장합니다.

## 주요 기능

### 번역 및 문서 조판 듀얼 작업 공간
- **이중 작업 공간 전환**: 시작 시 기본으로 「번역」이 열리며, 좌측 상단의 「조판」에서 내장 문서 조판 작업 공간으로 각 상태를 유지한 채 전환할 수 있습니다. `F8` 키로 전체 창 편집과 PDF 분할 보기를 전환합니다.
- **PDF 직접 삽입 및 일괄 가져오기**: 분할 조판 모드에서 왼쪽에 원본 PDF, 오른쪽에 문서를 표시합니다. 텍스트 도구(`F2`)로 PDF 문장에 마우스를 올린 뒤 좌클릭하면 확정된 원문을, 우클릭하면 확정된 번역문을 삽입합니다(`F6`으로 PDF 우측 가장자리 개요 미리보기 열기/닫기). 이미지 도구(`F3`)는 드래그 캡처를 삽입하며, `Alt`(macOS는 `Option`)를 누른 채 클릭하면 PDF 내부의 개별 이미지를 직접 추출합니다. 긴 분량은 **문장 개요에서 일괄 가져오기…** 로 페이지 범위를 지정해 번역문이나 대역을 한 번에 삽입하고 단일 실행 취소로 되돌릴 수 있습니다.
- **DOCX, 프로젝트 문서 및 조판 프리셋**: `.docx`를 직접 열고 저장할 수 있습니다(`.doc` / `.odt` 읽기·쓰기는 로컬 LibreOffice Writer 필요). 「조판 -> 프로젝트 문서」에서 여러 문서를 하나의 `.taproj` 프로젝트에 저장(로컬 제한: 단일 문서 256 MiB, 전체 합계 512 MiB)하고 현재 문서를 바꾸지 않고 「선택한 문서 내보내기」를 수행할 수 있습니다. 글꼴·단락·용지·다단을 저장하는 **조판 프리셋**, 자동 저장 및 백업, 편집기 우클릭 편집 및 AI 보조 명령을 지원합니다.
- **EPUB 3, 페이지 PDF 및 인쇄 미리보기**: 리플로우 EPUB 3(제목 스타일 기반 목차 자동 생성, 부동 이미지 본문 앵커 연동), 페이지 PDF 내보내기 및 인쇄 미리보기(`Ctrl+P` / `Command+P`, Windows는 연결된 PDF 프로그램 사용, macOS·Linux는 시스템 인쇄 사용)를 지원합니다.

### 듀얼 엔진 로컬 OCR 및 PDF 텍스트 레이어 추출
- **네이티브 텍스트 레이어 추출**: 텍스트 레이어가 포함된 PDF는 OCR을 실행하지 않고 「텍스트 레이어 추출」로 즉시 문장 개요를 생성할 수 있으며, 스캔 페이지나 깨진 텍스트 페이지는 자동 감지되어 OCR로 넘깁니다.
- **교차 대조**: 중·일·영·한 문서를 로컬 두 OCR 엔진으로 온디맨드 인식해 페이지 데이터를 기기 외부로 보내지 않고 자동 교차 대조를 수행할 수 있습니다.
- **시각적 차이 표시**: 대조 후 불일치 단어를 PDF 페이지에 빨간 테두리로 강조하고 문장 개요에서 글자 단위 차이(공백 차이는 점 기호로 표시)를 확인할 수 있습니다. 원문을 확정하면 빨간 테두리가 사라집니다.
- **전체 인식 및 다중 영역 OCR**: 현재 페이지를 우선 처리하고 나머지를 백그라운드에서 진행하는 **PDF 전체 인식**(300 / 600 DPI)과 누락되거나 줄바꿈된 문장을 한 페이지에서 여러 상자로 묶어 재인식하는 **영역 OCR**(`R`, 최대 600 DPI, 원클릭 실행 취소 지원)을 제공합니다.

### 양방향 문장 개요 및 문장 재구성
- **양방향 위치 이동 및 연속 키보드 번역**: PDF에서 문장을 클릭하면 문장 개요 항목이 열리고, 개요에서 클릭하면 PDF 위치로 이동합니다. 페이지를 넘어가는 문장은 시작 페이지에 귀속되며 다음 페이지에서도 클릭해 바로 이동할 수 있습니다. 우측 검사기 패널은 드래그로 너비를 조절해 기억하며, `Ctrl+Shift+Enter`(macOS는 `Command+Shift+Enter`) 또는 설정의 자동 이동으로 번역 확정 직후 다음 미번역 문장으로 이동할 수 있습니다.
- **분할 및 병합**: 원문이 확정된 문장은 커서 위치 분할, 마침표 기준 분할, 실시간 미리보기를 제공하는 **정규식으로 분할**(`S`)을 지원합니다. 탐색 모드에서 `Ctrl`(macOS는 `Command`) 클릭 또는 드래그로 인접하지 않은 문장까지 다중 선택해 Enter로 읽기 순서대로 병합(`Shift+S`)하며, 재구성 실행 취소(`Shift+Z`)도 가능합니다.
- **검토, 전체 찾기/바꾸기 및 사이드바 내장 QA 점검**: 태그, 검토 필요 표시, 삭제/복원, 테마 색상에 연동되는 OCR 경계 상자(`B`)·마우스 오버 번역(`H`)·썸네일 필터(`G`)를 지원합니다. `Ctrl+F`(macOS는 `Command+F`)로 전체 찾기 및 바꾸기(정규식 및 일괄 실행 취소 지원)를 수행하고, 우측 검사기의 **점검** 탭 또는 「도구 -> 번역 QA 점검…」에서 잠금 용어 누락, 빈 번역, 미해결 OCR 차이, 숫자 누락, 괄호/따옴표 짝 불일치를 오프라인 검사해 클릭으로 해당 문장으로 이동할 수 있습니다.

### 멀티 프로바이더 AI 지원 및 Pi Agent
- **우선순위 기반 AI 서비스 및 자동 폴백**: 「도구 -> 설정… -> AI 서비스」에서 **DeepSeek**, **Alibaba Cloud Bailian(백련)**, 사용자 지정 **OpenAI 호환** 또는 **Anthropic** 서비스를 추가하고 우선순위를 지정합니다. 주소와 API 키를 입력하면 모델 목록을 자동으로 불러와 편집 가능한 드롭다운에 표시하고 **연결 테스트**를 지원합니다. 요청 실패 시 순차적으로 다음 서비스로 폴백하며, **이미지 전송 허용**이 꺼진 서비스는 이미지 작업에서 제외됩니다(원격 주소는 HTTPS 필수, 로컬 루프백은 HTTP 허용).
- **보안 자격 증명 및 잔액 조회**: API 키와 순서는 OS 사용자 자격 증명 저장소에 보관됩니다(DeepSeek은 환경 변수 `DEEPSEEK_API_KEY` 폴백 지원). 「서비스 편집 -> 잔액 조회」에서 DeepSeek 잔액을 바로 확인하거나, 별도의 Alibaba Cloud RAM AccessKey로 백련 계정 잔액([QueryAccountBalance](https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-queryaccountbalance))을 조회할 수 있습니다.
- **AI 판독, AI 번역, 일괄 사전 번역 및 참조 문맥**: **AI 판독**(`F2`)은 선택 영역 이미지와 두 OCR 결과를 전송해 원문 후보를 제시하고, **AI 번역**(`F3`)은 첫 응답에서 두 가지 이상의 번역안과 해설을 제공합니다(DeepSeek은 사고 강도를 끄기/낮음/높음/최고로 설정 가능, 기본값 높음). 「도구 -> 일괄 사전 번역(초안)…」으로 페이지 범위를 지정해 문맥과 용어집을 반영한 미확정 **AI 초안**을 생성하고 개요에서 검토·확정·폐기할 수 있으며, 페이지 간 참조 문맥(`C`)과 전체 대화 기록도 프로젝트에 저장됩니다.
- **Pi Agent 일괄 처리**: 별도의 런타임 설치 없이 바로 사용할 수 있습니다. 스트리밍 및 도구 호출 지원 모델(우선순위 실행 또는 수동 선택), 3단계 권한 모드(**대화 전용**, **프로젝트 읽기 전용**, **검토 후 편집**), 멀티모달 첨부(이미지, PDF 첫 페이지, UTF-8 텍스트)를 지원하며, 제안된 일괄 수정 사항을 검토 후 적용합니다.

### 오프라인 사전, 언어 분석 및 용어 작업대
- **플로팅 사전 검색(`D`)**: PDF 위 단어나 구를 드래그해 텍스트 레이어, 기존 OCR 또는 즉시 영역 OCR로 조회합니다. 최초 검색 시 사전 데이터를 받아 이후 오프라인으로 사용할 수 있습니다(중→영, 영→중, 일→영, 한→중).
- **6개 뷰 언어 분석(`F6`)**: 형태소(단어 상세 첫 줄에 중국어 뜻 고정 표시), 구문 구조, 의존 관계, 의미, 수사, 원문-번역문 정렬 뷰를 제공합니다. 어의 잠금, 대안 구문 트리 생성 및 온디맨드 로컬 CJK 형태소 분석을 지원합니다.
- **프로젝트 전역 용어 작업대(`F5`)**: 풀블리드 3단 가상화 목록으로 전체 문서, 현재 페이지 또는 지정 페이지 범위(예: `1-5, 8`)에서 한·중·일·영 용어를 추출하며 선택적 AI 고급 판정 및 추천 번역 초안 생성을 지원합니다. 예문 강조 및 문장 바로가기, 일괄 확정/잠금/제외/병합, 사용자 지정 **개념 분류**, **언어별 번역**(`Ctrl+S` 저장), JSON / CSV / TSV 가져오기 및 내보내기를 제공하며 사전 팝업과 문장 우클릭에서 바로 용어를 추가할 수 있습니다. 확정·잠금 용어는 AI 번역, Pi Agent, 언어 분석 및 한국어 형태소 분석 사전에 자동 연동됩니다.

### 휴대용 프로젝트, 주석 및 Git 협업
- **단일 `.taproj` 아카이브**: 읽기 전용 원본 PDF, 듀얼 엔진 OCR, 확정 원문·번역문, 내장 조판 문서, 텍스트·펜 주석, 용어집, AI 대화, 보기 상태를 하나의 휴대용 파일로 저장합니다.
- **프로젝트 전체 실행 취소 및 다중 형식 내보내기**: `Ctrl+Z`(macOS는 `Command+Z`)로 작업 순서대로 되돌리고, 확정된 번역문을 페이지 범위 지정으로 번역문 TXT, 대역 TXT, 대역 Markdown, 번역문 Markdown(페이지 제목 포함 선택 가능)으로 내보낼 수 있습니다.
- **내장 Git 작업 공간(`Y`)**: 프로젝트 옆 `<파일명>.taproj.git` 저장소에서 변경 차이, 여러 줄 커밋, 브랜치 생성·전환·병합, 비파괴 복원을 관리합니다. 페이지·항목별 JSON과 개별 DOCX로 분할 저장해 겹치지 않는 변경은 자동 병합되며(Git 동기화 제한: 단일 파일 32 MiB, 작업 트리 384 MiB), HTTPS PDF 링크 첨부 및 SHA-256 지문 검증 포함 Git 프로젝트 가져오기를 지원합니다.

### 시력 보호 열람, 테마, 다국어 UI, 진단 및 업데이트
- **전역 용지 시력 보호 및 콘텐츠 인식 적응형 다크 모드**: **원본**, **세피아**, **부드러운 어둠**, **야간** 4가지 용지 외관을 PDF 리더, 분할 대조 PDF, 썸네일 및 조판 편집기에 일괄 적용합니다(화면 표시 전용이며 원본 문서나 내보내기 결과에는 영향을 주지 않습니다). 야간 모드는 AI 모델 없이 텍스트·배경·도형·사진 영역을 자동 구분하고 색상을 유지하는 명도 매핑으로 편안한 어두운 배경을 제공하면서 삽화와 사진의 자연스러운 색감과 명암을 보존합니다.
- **열람 편의성 및 인터페이스 모션**: 페이지 끝 스크롤 자동 페이지 넘김, 상단 바 미저장 표시와 전체 번역 진행률 표시줄, 방향 인식 페이지 전환·작업 공간 공유 축 전환·패널 및 오버레이 모션을 지원하며 설정에서 「인터페이스 애니메이션 줄이기」를 선택할 수 있습니다.
- **사용자 지정 테마 및 설정 검색**: 「도구 -> 설정…」 좌측에서 기능과 단축키를 검색할 수 있습니다. **테마 색상**에서 기본, 청옥, 붓꽃, 테라코타 프리셋을 전환하고 라이트/다크 RGB·16진수 색상을 편집해 프리셋으로 저장하면 번역과 조판 작업 공간 전체에 반영됩니다.
- **4개 언어 UI 및 오프라인 안내서**: 중국어(간체), 일본어, 한국어, 영어, 시스템 언어 따르기를 지원하며, 검색 가능한 오프라인 **사용 안내서**(`F4`)와 전체 단축키 사용자 지정(`F1`)을 제공합니다.
- **로그 및 업데이트**: **앱 로그**(추적 ID, 로컬 로테이션, JSONL 내보내기, 본문/프롬프트/API 키/원격 URL 미기록)와 **OCR 로그**(TXT 내보내기)를 내장했습니다. 안정 버전 확인과 병렬 분할 SHA-256 검증 다운로드를 지원합니다(Windows 자동 업데이트 설치, macOS·Linux 직접 다운로드).

---

## 다운로드 및 첫 실행

[GitHub Releases](https://github.com/PraySoftware/TranslateAssistant/releases)에서는 플랫폼마다 두 가지 압축 파일을 제공합니다. 릴리스 태그(`<tag>`)와 아래 표의 플랫폼 식별자(`<rid>`)에 맞는 파일을 내려받고 `SHA256SUMS.txt`로 무결성을 확인하세요.

- **자체 포함 버전**(`TranslateAssistant-<tag>-<rid>.zip`)에는 .NET 런타임이 포함되어 있어 압축을 풀고 바로 실행할 수 있습니다.
- **프레임워크 종속 버전**(`TranslateAssistant-<tag>-<rid>-framework-dependent.zip`)은 파일 크기가 더 작으며, 앱 아키텍처에 맞는 .NET 10 Runtime이 컴퓨터에 미리 설치되어 있어야 합니다.

앱 내 자동 업데이트 기능은 컴퓨터에 호환되는 런타임이 설치되어 있는지 확인합니다. 호환되는 런타임이 있으면 프레임워크 종속 버전을 우선 다운로드하고, 없으면 자체 포함 버전을 자동으로 다운로드합니다.

| 플랫폼 | 실행 파일 | PaddleOCR 장치 | Surya OCR 장치 | 비고 |
| --- | --- | --- | --- | --- |
| **Windows x64** (`win-x64`) | `TranslateAssistant.Desktop.exe` | CPU / DirectML (ONNX Runtime) | CPU | 첫 준비 전 OCR 데이터 디렉터리를 직접 지정할 수 있으며, DirectML 사용 시 별도 CUDA 설치가 필요 없습니다. |
| **macOS Apple Silicon** (`osx-arm64`) | `TranslateAssistant.app` | CPU | CPU / Metal | Apple Silicon에서 서명 및 검증되었습니다. 릴리스 노트에 임시 서명(ad-hoc)으로 표기된 경우 `SHA256SUMS.txt` 확인 후 [Apple 공식 안내](https://support.apple.com/ko-kr/102445)를 따르세요. |
| **Linux x64** (`linux-x64`) | `./TranslateAssistant.Desktop` | CPU | CPU | Ubuntu 24.04 x86_64(glibc, X11 / XWayland)에서 검증되었습니다. 두 버전 모두 PDFium과 Pi Agent용 Node.js를 포함합니다. |

### 즉시 실행 및 온디맨드 OCR 환경 준비
- 실행 시 OCR 다운로드를 기다리지 않고 바로 메인 작업 공간으로 진입합니다. 빈 화면에서는 시작 안내 카드를 제공하며 `.pdf`, `.taproj`, `.docx`, `.doc`, `.odt` 파일의 드래그 앤 드롭 열기를 지원합니다.
- PaddleOCR(PP-OCRv5 서버 모델 및 약 14 MB 한국어 전용 인식 모델)과 Surya OCR은 각각 독립적으로 온디맨드 준비되며, 최초 OCR 또는 Surya 대조 실행 시 `uv`를 통해 독립 Python 3.12 환경과 모델을 다운로드·캐시합니다.
- Surya 모델 가중치는 총 약 **1.71 GB**이며 병렬 분할 다운로드와 중단 후 이어받기를 지원합니다.
- GPU 가속은 **설정**에서 활성화할 수 있으며, 사용할 수 없을 때 자동으로 CPU로 전환됩니다. 각 엔진의 상태는 「설정 -> OCR 런타임」에서 확인할 수 있습니다.
- Surya 모델 가중치에는 업스트림 라이선스가 적용됩니다. 자세한 내용은 [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7)을 참고하세요.

---

## 기본 작업 흐름

1. **문서 열기**: **열기**에서 `.pdf` 또는 `.taproj` 파일을 선택합니다. `Ctrl`(macOS는 `Command`) + 마우스 휠로 커서 기준 확대/축소하고, `G` 키로 페이지 썸네일을 열 수 있습니다.
2. **OCR 실행**: 「도구 -> 설정… -> OCR」에서 인식 언어, 해상도(300 / 600 DPI), Surya 대조를 설정한 뒤 **PDF 전체 인식** 또는 **영역 OCR**(`R`)을 실행합니다.
3. **교정 및 재구성**: PDF 또는 **문장 개요**에서 항목을 선택해 두 엔진 결과를 비교·수정하고, 필요 시 **문장 분할**(`S`) 또는 병합(`Shift+S`) 후 `Ctrl+Enter`(macOS는 `Command+Enter`)로 확정합니다.
4. **검색, 분석 및 번역**: **사전 검색**(`D`), **언어 분석**(`F6`), **용어 작업대**, **AI 판독**(`F2`), **AI 번역**(`F3`), **Pi Agent**(`A`)로 번역문을 작성하고 확정합니다.
5. **조판 및 내보내기**: 「조판」 작업 공간으로 전환해 왼쪽 PDF에서 확정된 텍스트(`F2`)와 이미지(`F3`)를 삽입하고, **프로젝트 문서** 또는 DOCX로 저장한 뒤 EPUB 3, 페이지 PDF 또는 UTF-8 텍스트로 내보냅니다.
6. **Git 협업**: 「도구 -> Git 작업 공간」(`Y`)에서 로컬 커밋·브랜치 관리 및 원격 동기화를 수행하거나 「파일 -> Git에서 프로젝트 가져오기…」로 협업자 프로젝트를 불러옵니다.

단계별 오프라인 안내는 앱 내 「도움말 -> 사용 안내서」(`F4`)에서 확인할 수 있습니다.

<details>
<summary>주요 기본 단축키</summary>

| 기능 | 단축키 | 기능 | 단축키 |
| --- | --- | --- | --- |
| 탐색 모드 | `V` | 문장 분할 | `S` |
| 영역 OCR | `R` | 문장 병합 | `Shift+S` |
| 사전 검색 | `D` | 재구성 실행 취소 | `Shift+Z` |
| 텍스트 주석 | `T` | 검토 필요 표시 | `W` |
| 펜 주석 | `P` | 항목 삭제 | `X` |
| 빠른 확정(입력란 외부) | `E` | AI 문맥 선택 | `C` |
| 현재 입력란 확정 | `Ctrl+Enter` / `Cmd+Enter` | 확정 후 다음 미번역 문장으로 | `Ctrl+Shift+Enter` / `Cmd+Shift+Enter` |
| 페이지 탐색기 | `G` | OCR 경계 상자 전환 | `B` |
| 마우스 오버 번역 전환 | `H` | AI 판독 / 조판 텍스트 도구 | `F2` |
| AI 번역 / 조판 이미지 도구 | `F3` | AI 대화 기록 | `J` |
| Pi Agent | `A` | 언어 분석 / 조판 우측 개요 | `F6` |
| 전체 창 / PDF 분할 조판 전환 | `F8` | Git 작업 공간 | `Y` |
| 찾기 및 바꾸기(리더) | `Ctrl+F` / `Cmd+F` | 번역 QA 점검 | `Q` |
| 용어 작업대 | `F5` | 번역/조판 작업 공간 전환 | `F7` |
| 프로젝트 실행 취소 | `Ctrl+Z` / `Cmd+Z` | 단축키 목록 | `F1` |
| 사용 안내서 | `F4` | 이전 / 다음 페이지 | `Page Up` / `Page Down` |

모든 단축키는 「도움말 -> 단축키」(`F1`) 또는 하단 상태 표시줄에서 확인·변경·해제·초기화할 수 있습니다.

</details>

---

## 오프라인 사전 및 로컬 형태소 분석

| 항목 | 지원 언어 | 데이터 출처 / 구성 요소 | 상세 안내 및 라이선스 |
| --- | --- | --- | --- |
| **오프라인 사전** | 중→영, 영→중, 일→영, 한→중 | CC-CEDICT, ECDICT, JMdict (EDRDG), KRDICT | [docs/dictionary-data.md](docs/dictionary-data.md) |
| **로컬 CJK 형태소 분석** | 중국어, 일본어, 한국어 | `jieba`, `SudachiPy` + `SudachiDict core`, `kiwipiepy` | [docs/CJK-NLP.md](docs/CJK-NLP.md) |

사전 팩(로컬 SQLite 인덱스 구축)과 로컬 CJK 형태소 분석 도구는 설치 파일에 포함되지 않고 최초 사용 시 온디맨드로 다운로드·캐시되며, 초기화 이후에는 오프라인으로 동작합니다.

---

## 소스에서 빌드

.NET 10, Avalonia 12, PDFium, ProEdit(`ProEdit.Word.Avalonia` / `ProEdit.OpenXml`) 기반으로 구축되었으며, 독립된 Python OCR/NLP 워커와 Node.js Pi Agent 사이드카를 함께 사용합니다.

### 요구 사항
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) `>= 22.19.0` (`agent/` 내 Pi Agent 의존성 설치 시 필요)

### 테스트 및 실행

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

Pi Agent Node 의존성 로컬 설치:

```sh
npm ci --prefix agent --omit=dev
```

### 배포 빌드

대상 플랫폼에 맞는 명령을 선택하세요. `--self-contained`는 앱에 .NET 런타임을 포함하고, `--no-self-contained`는 대상 컴퓨터에 설치된 런타임을 사용합니다.

```sh
# 자체 포함 버전
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --self-contained -o artifacts/linux-x64

# 프레임워크 종속 버전
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/win-x64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --no-self-contained -o artifacts/osx-arm64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --no-self-contained -o artifacts/linux-x64-framework-dependent
```

<details>
<summary>개발용 환경 변수</summary>

| 환경 변수 | 설명 |
| --- | --- |
| `TRANSLATE_ASSISTANT_PYTHON` | PaddleOCR에 사용할 기존 Python 인터프리터 경로. |
| `TRANSLATE_ASSISTANT_SURYA_PYTHON` | Surya OCR에 사용할 기존 Python 인터프리터 경로. |
| `TRANSLATE_ASSISTANT_OCR_MODELS` | 로컬 PaddleOCR 모델 디렉터리 (`PP-OCRv5_server_det`, `PP-OCRv5_server_rec`, `korean_PP-OCRv5_mobile_rec`, ONNX 모델은 `_onnx` 접미사 추가). |
| `MODEL_CACHE_DIR` | Surya OCR 모델 가중치 사용자 지정 캐시 디렉터리. |
| `DEEPSEEK_API_KEY` | AI 서비스 설정에서 DeepSeek 키가 비어 있을 때 사용하는 환경 변수. |

</details>

---

## 문서 및 라이선스

- **프로젝트 라이선스**: [GNU General Public License v3.0](LICENSE)에 따라 배포됩니다.
- **내장 ProEdit 협업 모듈**: [third_party/ProEdit.Collaboration.Editor/LICENSE](third_party/ProEdit.Collaboration.Editor/LICENSE) (MIT 라이선스).
- **오프라인 사전 데이터 및 라이선스**: [docs/dictionary-data.md](docs/dictionary-data.md) ([JMdict 문서](docs/EDRDG/JMdict-EDRDG-documentation.txt) 및 [EDRDG 라이선스](docs/EDRDG/JMdict-EDRDG-licence.txt) 포함).
- **로컬 CJK NLP 구성 요소 및 고지**: [docs/CJK-NLP.md](docs/CJK-NLP.md) 및 [ocr/CJK-NLP-NOTICES.txt](ocr/CJK-NLP-NOTICES.txt).
- **업스트림 OCR 모델**: [PaddleOCR PP-OCRv5](https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html), [한국어 PP-OCRv5 인식 모델](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec), [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7).
