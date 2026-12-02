# StockWidget

다른 작업을 하면서도 국내·미국 관심종목의 시세를 빠르게 볼 수 있는 Windows 11 x64 데스크톱 위젯입니다.

**[Windows 설치 ZIP 받기](https://github.com/MaoEmong/StockWidget/releases/download/v1.0.0/StockWidget-1.0.0-win-x64.zip)** · **[설치·토스 연결 설명서](docs/quick-start.md)**

[한국어 안내 PDF](https://github.com/MaoEmong/StockWidget/releases/download/v1.0.0/StockWidget-1.0.0-quick-start-guide-ko.pdf) · [v1.0.0 릴리즈](https://github.com/MaoEmong/StockWidget/releases/tag/v1.0.0)

![애플 1분봉 차트. 현재가·평단·상승 및 하락 알림가가 오른쪽 원화 가격축과 원화·달러 범례에 표시된다.](docs/screenshots/portfolio-minute.png)

**1분봉 차트** · 모의 체결에서 애플 현재가 103달러를 표시한 화면입니다. 평단 100달러에 상승 5%와 하락 7%를 설정해 알림가 105달러와 93달러를 함께 표시합니다.

## 앱 화면

### 작은 위젯

![작은 위젯에 삼성전자와 애플 등 관심종목의 현재가, 등락률, 매수·매도 호가가 세로로 표시된다.](docs/screenshots/small.png)

관심종목의 현재가, 호가, 전일 대비와 내 평단 대비를 한 카드에 모았습니다. Windows 배포본의 예시 시세 화면입니다.

### 하단 시세바

![하단 시세바에 애플과 엔비디아 카드가 가로로 나란히 펼쳐지고 오른쪽에 메뉴 버튼이 있다.](docs/screenshots/portfolio-ticker.png)

화면 아래에 붙여 두고 카드를 좌우로 끌어 목록을 봅니다. Windows 배포본의 예시 화면에서 애플·엔비디아 카드와 메뉴를 담았습니다. [시세바 전체 화면](docs/screenshots/ticker.png)

### 보유 종목 가져오기

![보유 종목 가져오기 창에 애플 보유 수량과 보유 평단, 현재 평단, 교체 시 달라지는 상승·하락 알림가가 표시된다.](docs/screenshots/portfolio-holdings.png)

토스증권 연결 후 보유 종목의 수량과 평단을 미리 보고 원하는 항목만 추가합니다. 기존 평단을 바꿀 때는 달라지는 알림가를 확인할 수 있습니다. 모의 계좌와 보유 데이터로 촬영했습니다.

## 구현

C#과 WPF(.NET 10)로 작은 창과 하단 시세바, 반투명 설정 창을 만들었습니다. 차트는 WebView2에서 로컬 TradingView Lightweight Charts로 그립니다. 토스 REST 응답으로 초기 시세와 과거 봉을 채우고, WebSocket 체결을 받아 위젯과 진행 중인 분봉을 갱신합니다. 차트에는 표시할 데이터만 넘기고 토스 키와 토큰은 WPF 쪽에서 관리합니다.

- **첫 체결 대기** · 초기 현재가가 비면 최근 체결을 조회합니다. 차트에 완료 봉만 있으면 종가와 시각을 참고가로 표시합니다. 새 실시간 체결을 우선하고 조회값이나 참고가로 새 분봉과 알림을 만들지 않습니다.
- **원화 표시와 알림** · 미국 종목은 참고 환율이 유효할 때 원화를 크게, 달러를 함께 보여 줍니다. 환율이 없으면 달러로 표시하며 평단 수익률과 상승·하락 알림은 원래 거래 통화로 계산합니다.
- **보유 종목 적용** · 선택한 종목만 저장합니다. 기존 관심종목 순서와 알림을 보존하고, 평단 교체는 항목별로 확인합니다.

## 소스에서 실행

Windows 11 x64와 .NET 10 SDK가 필요합니다. 차트를 열려면 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download-section)이 필요합니다. 저장소 루트의 PowerShell에서 실행합니다.

```powershell
cd StockWidget
dotnet run -c Release
```

## 검증

Windows x64에서 배포 ZIP을 풀어 예시 위젯과 차트, 창 합성·크기 조절·휠·드래그를 확인했습니다. 모의 응답과 체결로 1분봉 자동 갱신, 미국 종목의 가격·환율 처리, 보유 가져오기와 양방향 평단 알림 판정을 검사했습니다. 1.0.0 배포 검사에서는 실제 토스 계정·장중 체결, Windows 알림 표시, 다중 모니터·혼합 DPI를 확인하지 않았습니다.

[개발문서와 검사 방법](docs/01_functional-requirements.md) · [1.0.0 릴리즈 노트](docs/releases/v1.0.0.md) · [차트 라이브러리 고지](StockWidget/ChartAssets/NOTICE.txt)
