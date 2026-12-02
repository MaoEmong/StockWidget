# StockWidget 시작하기

**Windows 11 x64 · StockWidget 1.0.0**

## 1. ZIP을 풀고 위젯 열기

- **ZIP을 직접 받았어요.** 받은 파일을 PC에 저장하고 파일 탐색기에서 찾으세요. 보통 왼쪽의 **다운로드** 폴더에 있습니다. GitHub 계정 없이 이 파일로 시작할 수 있습니다.
- **설치 파일을 내려받을래요.** [Windows 설치 ZIP 받기](https://github.com/MaoEmong/StockWidget/releases/download/v1.0.0/StockWidget-1.0.0-win-x64.zip)를 누르세요. [한국어 안내 PDF 받기](https://github.com/MaoEmong/StockWidget/releases/download/v1.0.0/StockWidget-1.0.0-quick-start-guide-ko.pdf)와 [v1.0.0 릴리즈](https://github.com/MaoEmong/StockWidget/releases/tag/v1.0.0)도 로그인 없이 열 수 있습니다.

### ① ZIP 찾기 · ② 압축 풀기

파일 이름이 **StockWidget-1.0.0-win-x64.zip**인지 확인합니다. ZIP을 마우스 오른쪽 버튼으로 눌러 **모두 압축 풀기**(화면에 따라 **압축 풀기…**)를 고릅니다. 다음 창에서 **압축 풀기** 또는 **추출**을 누릅니다.

<p class="figure-pair">
<img src="screenshots/quick-start/01-zip.png" alt="파일 탐색기에서 선택한 StockWidget-1.0.0-win-x64.zip 파일" width="260">
<img src="screenshots/quick-start/02-extract.png" alt="Windows 압축 풀기 메뉴 항목" width="196">
</p>

### ③ StockWidget.exe 실행

압축을 푼 폴더에서 **StockWidget.exe**를 두 번 누릅니다. Windows가 확장자를 숨기면 **StockWidget**으로 보입니다. 위젯을 옮길 때는 압축을 푼 폴더 전체를 옮기세요.

<img src="screenshots/quick-start/03-exe.png" alt="압축을 푼 폴더에서 선택한 StockWidget.exe" width="198">

### ④ 첫 실행 성공 확인

**관심종목** 창에 **예시 시세**가 보이면 실행 성공입니다. 목록이 비어 있으면 **☰ → 설정 → 종목 검색**에서 종목을 추가하세요.

<img src="screenshots/quick-start/04-demo.png" alt="예시 시세가 표시된 실제 위젯. 예시로 삼성전자 카드를 미리 추가한 화면" width="324">

<small>위젯의 예시 화면에는 삼성전자를 미리 넣었습니다.</small>

<!-- page -->

## 2. 내 토스증권 계정 연결하기

### 토스에서 두 값 발급받기

1. [토스증권 Open API 이용 안내](https://home.tossinvest.com/ko/open-api)를 열고 **본인 토스증권 계좌**로 PC 웹에 로그인합니다. **설정 → Open API**에서 이용 신청과 키 발급을 진행합니다.
2. 앱을 쓸 장소에서 브라우저로 **내 공인 IP**를 검색합니다. 토스증권 PC 웹의 **설정 → Open API → 허용 IP 관리**에서 주소를 등록합니다. 집과 회사에서 쓸 경우 두 장소의 IP를 각각 등록합니다. [토스 공식 허용 IP 안내](https://developers.tossinvest.com/docs/auth)

### ⑤ 위젯 메뉴 열기 · ⑥ 토스 연결 설정

위젯 오른쪽 위의 **☰ → 설정 → 토스 연결 설정**을 누릅니다.

<p class="figure-pair">
<img src="screenshots/quick-start/05-menu.png" alt="위젯의 햄버거 버튼과 설정 메뉴" width="342">
<img src="screenshots/quick-start/06-settings.png" alt="위젯 설정의 토스 연결 설정 버튼" width="148">
</p>

### 발급받은 값을 같은 이름의 칸에 넣기

| 화면 번호 | 토스에서 받은 값 | 위젯 입력 칸 |
| --- | --- | --- |
| ① | 앱키 / Client ID | **Client ID** |
| ② | 시크릿키 / Client secret | **Client secret** |

③ 두 칸을 채운 뒤 **새 키 저장 후 연결**을 누릅니다. 키를 다른 사람에게 보내거나 캡처에 담지 마세요.

<img src="screenshots/quick-start/07-credentials.png" alt="실제 토스 연결 설정 창의 빈 Client ID 칸, 빈 Client secret 칸, 새 키 저장 후 연결 버튼" width="460">

<!-- page -->

## 3. 연결 확인과 보유 종목 넣기

### 위젯에 ‘연결됨’이 보이면 성공

키를 저장했다는 안내가 나온 뒤, 위젯 또는 연결 설정 화면에 **연결됨**이 표시되는지 확인합니다. 보유 종목을 불러올 수 있게 되면 연결 설정에 **내 보유 종목으로 설정** 버튼이 나타납니다.

<img src="screenshots/quick-start/08-connected.png" alt="모의 연결 화면의 연결됨 문구와 내 보유 종목으로 설정 버튼" width="360">

<small>모의 연결 화면입니다. 실제 계정이나 키를 사용한 화면이 아닙니다.</small>

### 보유 종목을 관심종목에 추가

**내 보유 종목으로 설정**을 누릅니다. 나중에 열 때는 **☰ → 설정 → 보유 종목 가져오기**를 사용합니다. 계좌가 여러 개면 앱에서 한 계좌를 고르고, 표시할 종목에 체크한 뒤 **선택 적용**을 누릅니다.

### 잘 안 될 때

| 화면에서 보이는 상황 | 먼저 해볼 일 |
| --- | --- |
| 앱이 열리지 않아요 | ZIP에서 **모두 압축 풀기**를 실행한 뒤 풀린 폴더에서 **StockWidget.exe**를 엽니다. |
| 저장했는데 연결에 실패해요 | Client ID와 Client secret을 맞는 칸에 넣었는지, 현재 공인 IP가 토스 허용 목록에 등록됐는지 확인합니다. 등록을 마쳤다면 **저장 키로 연결**을 누릅니다. |
| 집에서는 되는데 회사에서는 안 돼요 | 회사에서 사용하는 공인 IP를 추가합니다. 회사 VPN을 켜고 사용할 예정이면 VPN을 켠 상태의 공인 IP를 확인합니다. |
| 연결됐는데 현재가가 비어 있어요 | 카드 아래 상태와 시세 시각을 확인합니다. 첫 체결을 기다리는 동안에는 가격이 비어 있거나 이전 가격이 표시될 수 있습니다. |
| 차트에 WebView2 오류가 떠요 | [Microsoft WebView2 다운로드](https://developer.microsoft.com/microsoft-edge/webview2/#download-section)에서 **Evergreen Standalone Installer x64**를 설치한 뒤 위젯을 다시 엽니다. |
