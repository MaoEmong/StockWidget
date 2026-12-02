# StockWidget 기능과 개발 안내

StockWidget은 국내·미국 관심종목 시세를 Windows 11 x64 데스크톱에 보여 주는 C#·WPF 앱입니다. 이 문서는 현재 구현과 검증 범위를 설명합니다. 최초 기획과 사용 방법은 별도 문서에서 볼 수 있습니다. [최초 명세](00_stock-widget-spec.md) · [README](../README.md)

## 기능과 동작

| 기능 | 현재 동작 |
| --- | --- |
| 두 화면 모드 | 작은 관심종목 창과 화면 하단 시세바를 전환합니다. 햄버거 메뉴에서 항상 위, 모드 전환, 설정, 닫기를 선택합니다. 작은 창은 제목을 끌어 이동합니다. |
| 하단 시세바 크기 | 양옆 손잡이는 너비를, 위쪽 손잡이는 높이를 조절합니다. 아래쪽은 모니터 작업 영역 하단에 맞춥니다. |
| 설정·종목 검색·토스 연결 설정 | 세 창은 위젯과 동일한 테마의 비모달 창입니다. 내부 제목을 끌어 각 창을 움직이고 `×` 또는 Esc로 닫습니다. 여는 위치는 현재 작업 영역 안으로 보정합니다. |
| 종목 카드와 순서 | 두 모드가 같은 고정 크기의 카드를 사용합니다. 작은 창에서는 위아래, 가로 모드에서는 좌우로 끌어 탐색합니다. 클릭으로 선택하고 설정의 `맨 앞으로`·`위로`·`아래로`로 순서를 바꿉니다. 순서는 두 모드와 재실행에 적용합니다. |
| 반투명 배경 | 설정의 10~100% 슬라이더는 검정 배경 알파만 즉시 바꿉니다. 위젯·설정·검색·토스 연결 설정·차트는 같은 값을 공유합니다. 저장값이 없는 경우 알파 120/255(약 47%)를 사용합니다. |
| 종목 관리 | 설정의 종목 검색이 추가 진입점입니다. 설정에서는 별도로 대상 종목을 골라 삭제하거나 평단가와 알림 비율을 설정합니다. 최대 50개 관심종목을 저장합니다. |
| 보유 종목 가져오기 | 토스 연결 성공 후 연결 창이나 위젯 설정에서 엽니다. 선택 계좌의 국내·미국 보유 종목과 수량·평단·통화를 검토한 뒤 체크한 변경만 적용합니다. |
| 시세 | 국내 현재가와 최우선 매수·매도 호가는 원화, 미국은 참고 환율을 적용한 원화와 원래 USD 가격을 표시합니다. 환율 없이도 USD 가격을 표시합니다. 카드에서 시세·호가·환율 시각을 확인할 수 있습니다. `전일 대비`와 `내 평단 대비`는 각각 빨강·파랑·중립색으로 표시하며 필요한 값이 없으면 `—`로 표시합니다. |
| 종목 차트 | 두 모드의 `차트` 버튼이나 카드의 Enter로 종목별 창을 엽니다. 분봉 드롭다운과 일봉, 상단과 축의 현재가, 수신 시각, 십자선 OHLC, 거래량, 이동평균을 표시합니다. 현재가·평단·상승 알림가·하락 알림가는 선과 범례에 표시합니다. 휠·축 확대, 과거 탐색, 최신 복귀와 독립 창 크기 조절을 지원합니다. |
| 토스 연결과 모드 복원 | 설정 창에서 `예시 시세`를 선택하거나, `토스 연결 설정`에서 저장 키로 연결·새 키 저장 후 연결을 선택합니다. 기존 설정에 모드 값이 없으면 저장 키를 읽을 수 있을 때 실제 연결을 시도합니다. 명시적으로 선택한 시세 모드는 다시 실행할 때 복원하며, 저장 키가 없거나 읽을 수 없으면 예시 시세와 안내를 표시합니다. |
| 알림 | 현재가의 평단 대비 수익률이 저장된 상승 % 이상 또는 하락 %의 음수 이하에 도달하면 해당 방향으로 한 번 알립니다. 각 방향은 자기 경계를 벗어났다가 다시 닿으면 다시 알립니다. 비워 둔 방향은 비활성입니다. |

주문과 체결 내역 확인은 토스증권에서 합니다. 실시간으로 받은 개별 체결을 합해 전체 거래량으로 표시하는 기능은 범위 밖입니다.

### 검색과 직접 추가

1. 시장을 고르고 한글 종목명 또는 코드·티커로 부분 일치 검색합니다. 이름·코드·거래소·유형을 확인하고 결과를 선택해 추가합니다.
2. 처음 조회하거나 저장한 지 하루가 지난 목록을 갱신할 때는 시장별로 로딩 상태를 표시합니다. 수동 새로고침도 제공합니다. 갱신에 실패하면 저장한 목록이 있는 경우 저장 시각과 함께 사용합니다. 첫 조회와 갱신에는 활성 토스 연결이 필요합니다.
3. 목록을 사용할 수 없을 때만 검색창에 **코드 직접 추가**를 표시합니다. 국내는 숫자가 포함된 영문·숫자 6자리, 미국은 영문으로 시작하는 20자리 이내의 영문·숫자 티커를 검사합니다. 미국 티커의 구분 기호는 `.` 또는 `-`를 허용합니다. 시장과 코드를 별도 확인한 뒤에만 등록합니다.
4. 유효한 목록에 검색 결과가 없거나 코드가 잘못됐거나 이미 등록된 종목이면 알립니다. 조회 실패와 빈 결과에서 검색어를 자동 등록하지 않습니다. 직접 추가의 입력 형식 검사는 실제 상장 여부 확인과 별개입니다.

목록은 토스증권 `GET /api/v1/stocks/all`을 국내 KOSPI·KOSDAQ·KR_ETC, 미국 NYSE·NASDAQ·AMEX·US_ETC별로 조회해 시장 단위로 저장합니다. 시장 내 모든 거래소 조회가 성공해야 기존 저장 목록을 교체합니다. 종목명 검색은 목록에 제공되는 한글 필드를 사용합니다. [토스증권 Open API 명세](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

### 전일 대비·내 평단 대비와 시세 요청

`GET /api/v1/prices`의 현재가와 웹소켓 체결 메시지는 전 거래일 종가나 같은 기준의 등락률을 제공하지 않습니다. 시세와 호가는 기존 경로를 사용하고, 실제 전일 대비는 별도 토스 랭킹 경로에서 제공하는 스냅샷을 사용합니다. 예시 모드는 모의 전일 종가로 계산합니다. [시세·캔들](https://developers.tossinvest.com/docs/market-data) · [실시간 체결](https://developers.tossinvest.com/docs/trade)

내 평단 대비는 화면에 보이는 시세와 종목에 저장된 양수 평단가를 사용합니다. 두 수치는 [공통 계산](../StockWidget.Core/PriceChange.cs)을 사용하며 카드에서 각각 소수점 두 자리로 표시합니다. 예를 들어 전일 종가가 100, 평단가가 110, 현재가가 105라면 전일 대비 `+5.00%`, 내 평단 대비 `-4.55%`입니다. 평단 저장·삭제는 새 시세를 기다리지 않고 카드를 갱신합니다. 단절 때는 이전 시세에 따른 내 평단 대비를 표시할 수 있으며, 카드의 시각에 `이전 시세`가 붙습니다.

### 평단과 방향별 알림

설정의 `상승 %`와 `하락 %`는 각각 양수 또는 빈 칸입니다. 양쪽 경계를 비교할 때 반올림 전 수익률을 사용합니다. 반대 방향으로 한 번에 넘어간 체결도 즉시 판정하고, 한 방향의 임계값만 수정하면 다른 방향의 반복 방지 상태는 유지합니다. 뒤늦은 체결 시각과 초기 조회값은 판정을 바꾸지 않습니다. 단절 뒤에도 마지막 체결 시각을 기준으로 이전 값을 거르며, 복구 후 첫 유효 체결을 판정합니다. 알림 제목에는 상승·하락이, 본문에는 판정할 때의 현재가·평단·방향별 임계값이 표시됩니다.

종목의 `Thresholds`가 없는 구형 설정의 단일 `Percent`는 `RisePercent`와 `FallPercent`로 한 번 이전합니다. 다음 저장에서는 `Thresholds` 안의 두 값을 기록하며, 한쪽 또는 양쪽의 `null`은 꺼진 상태입니다. 새 형식이 있으면 남아 있는 구형 값을 적용하지 않습니다. 평단과 비율의 검증을 마친 뒤 한 번에 저장합니다. 무효 입력이나 저장 실패에서는 기존 값을 유지합니다. 알림 해제는 평단을 보존하며, `평단 지우기`만 평단과 두 알림을 함께 제거합니다.

REST 현재가·호가는 `MARKET_DATA`, 랭킹은 `RANKING`, 캔들은 `MARKET_DATA_CHART` 한도 그룹입니다. 한도는 토스 응답 헤더에서 확인합니다. 공식 WebSocket 한도는 연결당 채널×종목 100건, 구독 선언 초당 5회입니다. 위젯은 체결과 호가를 함께 구독하므로 최대 50종목을 허용합니다. 순서 변경에는 API 요청이 없고, 추가·삭제는 짧게 묶은 뒤 기존 연결을 닫고 유효 토큰을 재사용합니다. [시세 요청 그룹](https://developers.tossinvest.com/docs/market-data) · [연결·구독 한도](https://developers.tossinvest.com/docs/connection) · [인증](https://developers.tossinvest.com/docs/auth)

### 전일 대비 랭킹 스냅샷

토스 OpenAPI v1.2.31의 `GET /api/v1/rankings`에서 `MARKET_TRADING_AMOUNT`와 `MARKET_TRADING_VOLUME`의 `price.changeRate`는 전일 대비입니다. 소수 비율 `0.0125`는 카드에서 `+1.25%`로 표시합니다. `TOP_GAINERS`와 `TOP_LOSERS`는 조회 기간의 시작가 기준입니다. 시장별 최대 상위 100종목을 반환하며 일부 항목이 빠질 수 있습니다. `rankedAt`은 목록 집계 기준 시각이고 응답 종목마다 별도의 체결 시각이 주어지지는 않습니다. [토스증권 OpenAPI v1.2.31](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

위젯은 `type=MARKET_TRADING_AMOUNT`, `duration=realtime`, `count=100`을 사용하고 요청 시장의 관심종목과 종목코드·통화가 일치하는 값을 표시합니다. 카드에는 집계 시각, 도움말에는 집계·조회 시각과 상위 100종목 적용 범위가 표시됩니다. 빈 목록·미포함·통화 불일치·`changeRate` 누락·만료·조회 실패는 해당 시장의 전일 대비만 `—`로 바꿉니다. 기준이 더 오래된 응답과 이전 시세 연결의 응답은 적용에서 제외합니다. 동일한 `rankedAt`을 다시 받아도 유효 기간은 늘어나지 않습니다.

관심종목이 있는 시장을 묶어 시장별 최대 분당 한 번 요청하며, 집계 후 3분까지 표시합니다. 두 수치는 위젯 정책입니다. 토스의 실제 장중 갱신 주기와 세션별 가용성은 미검증입니다. 한 시장의 요청이 진행 중이면 추가 요청을 기다립니다. `429` 이후에는 `Retry-After`가 끝날 때까지 랭킹 요청을 쉬며 헤더가 없으면 1분 동안 쉽니다. `401`을 받은 토큰은 랭킹 요청에서 제외하고 해당 시장을 대시로 표시합니다. 다른 시장은 기존 유효 값의 집계 만료까지 표시할 수 있습니다. 유효 토큰이 없으면 랭킹 조회를 건너뜁니다. 토큰 발급·갱신과 시세 WebSocket은 기존 연결에서 관리합니다. [토스증권 인증](https://developers.tossinvest.com/docs/auth) · [실시간 연결](https://developers.tossinvest.com/docs/connection)

### 캔들 차트와 평단선

실제 차트는 `GET /api/v1/candles`의 `symbol`, `interval=1m|1d`, `adjusted=false`를 사용하고 두 단위 각각 최대 200개를 요청합니다. 한도 그룹은 `MARKET_DATA_CHART`입니다. 토스의 1분봉 `timestamp`는 종료 시각입니다. 이전 앱은 이 값을 시작 시각처럼 사용해 REST 봉이 실시간 체결과 한 분 어긋났습니다. 이제 종료 시각에서 1분을 빼 `[종료−1분, 종료)` 구간의 시작으로 맞춥니다. 시각 오프셋, OHLC, 통화(KRW 또는 USD)를 검증합니다. 분봉은 PC 현지 시각, 일봉은 응답의 거래일을 사용합니다. **당시 거래 가격**은 주식분할 등을 과거 가격에 반영하기 전의 가격입니다. [토스증권 공식 캔들 명세](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

시장·심볼별로 한 차트 창을 사용합니다. 같은 연결 세대에 시장·심볼·통화가 맞고 시각에 오프셋이 있는 체결을 전달합니다. 이전 세대, 시각 역전, 같은 시각·가격의 반복, 수신 시점보다 2분 이상 지난 체결을 버립니다. 기기와 거래소의 작은 시계 차이를 위해 미래 방향으로 최대 2초 허용합니다. 늦은 REST 응답은 같은 분의 시가와 가격 범위를 보완하며, 이미 관측한 최신 체결가는 종가에 유지합니다. 새 분의 첫 실제 체결에서 봉이 생깁니다. 단절 시 이전 봉과 마지막 시세를 보존하고, 복구할 때 유효 토큰으로 분봉을 한 번 보완합니다. 일봉을 보고 있으면 분봉으로 돌아갈 때 보완합니다. 차트는 새 체결이 90초간 없으면 그 상태를 안내합니다. 2분·2초·90초는 위젯 정책입니다. [토스증권 체결 명세](https://developers.tossinvest.com/docs/trade)

창 열기, 다른 원본 단위로 전환, 모드 변경, 복구 또는 `다시 조회`에 필요한 REST 요청만 합니다. 같은 요청은 공유하고 결과를 30초간 재사용합니다. 현재 토큰이 없거나 거절됐으면 차트에 상태를 표시하며 `429`의 `Retry-After`를 따릅니다. 차트에서 별도 인증이나 체결 구독을 시작하지 않습니다. 알림은 기존 경로에서 수신마다 판정하고, 차트는 변경이 있을 때 화면 갱신을 최대 약 초당 7회로 묶습니다.

3·5·10·15·30분봉은 `GET /api/v1/market-calendar/KR|US` 응답의 거래일과 세션 시작·종료 시각을 사용합니다. 국내는 KRX+NXT 통합 세션, 미국은 데이·프리·정규·애프터 세션이며, API의 미국 현지 조회 날짜는 뉴욕 시간으로 구합니다. 시장별 같은 날짜 요청은 공유합니다. 한 세션에 온전히 속하는 1분봉만 세션 시작에 맞춰 묶고, 공백·미완성·예정 시간보다 짧은 봉은 빈 몸통으로 표시합니다. 캘린더 누락과 겹치는 경계에서 소속을 확인할 수 없는 봉은 집계에서 제외합니다. 일봉에 포함되는 체결 세션을 공식 문서에서 확인할 수 없어 **일봉은 조회 기준**으로만 표시합니다. [토스증권 공식 시장 캘린더](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

거래량은 토스 REST의 각 봉 `volume`만 사용합니다. 값이 없거나 형식이 잘못되면 OHLC를 유지하고 거래량만 숨깁니다. 합성 분봉의 거래량은 완성된 전체 구성 봉에 REST 거래량이 있을 때만 합산합니다. 체결 스트림은 중간 프레임 유실이 가능하므로 수신량을 공식 거래량으로 합산하지 않습니다. MA 5·20·60·120은 필요한 개수의 연속 완성 종가를 사용합니다. 분봉의 공백·진행·미완성 봉에 닿으면 누적 구간을 다시 시작합니다. 일봉은 공식 REST가 반환한 거래일 관측 순서로 계산합니다. 분봉 공백은 축에서 빈 칸으로 표시하며 실제 경과 시간에 비례해 축 너비를 늘리지 않습니다.

주·월·년은 공식 직접 조회 단위 밖입니다. 구현할 경우 시장 현지 거래일로 주(월요일 시작), 달, 해를 분류하고 첫 봉 시가·최대 고가·최소 저가·마지막 종가를 사용합니다. 전체 구성 일봉의 거래량이 있을 때만 합산하며 맨 앞이나 진행 중인 마지막 구간은 부분 집계로 표시해야 합니다. 200거래일 한 페이지로 1년 전체를 보장할 수 없으므로 `nextBefore` 페이지 조회와 세션·이력 검증이 필요합니다. 이번 버전은 주·월·년을 제공하지 않습니다. [토스증권 공식 페이징 및 캔들 명세](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

WPF가 기존 인증과 HTTPS·WebSocket 연결을 소유합니다. 비모달 차트 창은 다른 보조 창과 같은 배경 브러시를 사용합니다. `WebView2CompositionControl`, HTML과 차트의 캔버스는 투명하게 두어 WPF 배경 알파가 한 번 적용됩니다. 진행·미완성 봉은 내부가 투명하고 방향색 테두리를 표시합니다. Windows SDK 참조를 위해 앱과 차트 검사 프로젝트는 `net10.0-windows10.0.19041.0`을 대상으로 하며 배포본에 `Microsoft.Windows.SDK.NET.dll`과 `WinRT.Runtime.dll`이 들어갑니다. 렌더러는 로컬 `ChartAssets`만 읽고 스크립트 외부 연결·새 창·권한을 막습니다. WPF에서 건네는 메시지는 가격·봉·통화·시각·출처·상태·평단의 표시값입니다. 렌더러에서 WPF로는 로컬 주소의 준비·프레임·선택 범위·닫기 메시지를 처리합니다. Lightweight Charts v5.2.0을 Apache 2.0 라이선스 및 NOTICE와 함께 배포합니다. WebView2 SDK는 1.0.4370.26이며 Evergreen Runtime은 대상 PC에 별도로 있어야 합니다. [Microsoft WPF 합성 호스트](https://learn.microsoft.com/microsoft-edge/webview2/platforms/wpf) · [TradingView 라이선스](https://github.com/tradingview/lightweight-charts) · [Microsoft 런타임 배포](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution)

## 코드 구조와 설계

| 영역 | 파일 | 설계 |
| --- | --- | --- |
| 앱과 화면 | [MainWindow.xaml](../StockWidget/MainWindow.xaml), [MainWindow.xaml.cs](../StockWidget/MainWindow.xaml.cs), [WidgetTheme.xaml](../StockWidget/WidgetTheme.xaml) | WPF가 창, 두 시세 레이아웃, 시세 표시 주기와 메뉴를 관리합니다. 하단 손잡이는 화면 좌표로 움직임을 계산하고 작업 영역 안에서 크기와 위치를 보정합니다. |
| 비모달 창과 관심종목 | [WidgetPopup.cs](../StockWidget/WidgetPopup.cs), [SettingsWindow.cs](../StockWidget/SettingsWindow.cs), [StockSearchWindow.cs](../StockWidget/StockSearchWindow.cs), [CredentialsWindow.cs](../StockWidget/CredentialsWindow.cs) | 세 창은 위젯을 수명 주기상 소유자로 두고 `Show()`로 엽니다. 동일 테마와 브러시를 공유하며 내부 제목은 드래그 영역입니다. 설정 창은 종목 선택, 순서 변경, 알림과 삭제를 다룹니다. |
| 시세 모드와 연결 | [MainWindow.xaml.cs](../StockWidget/MainWindow.xaml.cs), [TossClient.cs](../StockWidget/TossClient.cs) | 예시는 타이머에서 생성합니다. 실제 시세 모드는 저장 키와 OAuth 2.0 토큰으로 REST 초기 조회와 WebSocket 구독을 수행합니다. 일시적 단절은 이전 시세를 남기고 지수형 대기로 재연결·재구독합니다. 앱 내 연결 시도는 직전 작업 취소와 종료 이후에 시작합니다. |
| 랭킹 전일 대비 | [RankingFeed.cs](../StockWidget/RankingFeed.cs), [MainWindow.xaml](../StockWidget/MainWindow.xaml), [Models.cs](../StockWidget/Models.cs) | 관심 시장의 스냅샷만 메모리에 보관하고 기존 연결의 유효 토큰을 읽습니다. 공식 소수 비율에 100을 곱해 표시합니다. 알림 계산에 사용하는 시세와 평단 데이터는 별도입니다. |
| 종목 차트 | [ChartWindow.cs](../StockWidget/ChartWindow.cs), [ChartSurface.cs](../StockWidget/ChartSurface.cs), [chart.js](../StockWidget/ChartAssets/chart.js), [CandleClient.cs](../StockWidget/CandleClient.cs), [LiveCandleSeries.cs](../StockWidget/LiveCandleSeries.cs), [MarketCalendarClient.cs](../StockWidget/MarketCalendarClient.cs) | WPF가 원본 봉 조회와 연결 세대를 관리하고, 로컬 차트가 시각화와 입력을 처리합니다. 과거 탐색 시 시간 위치를 유지합니다. |
| 시세 반영과 알림 | [QuoteAccumulator.cs](../StockWidget.Core/QuoteAccumulator.cs), [PriceAlert.cs](../StockWidget.Core/PriceAlert.cs), [AlertNotification.cs](../StockWidget/AlertNotification.cs), [Models.cs](../StockWidget/Models.cs) | 체결과 호가를 따로 보관합니다. 수신 때마다 두 경계를 판정하고 화면은 최대 초당 10회로 묶습니다. 판정 결과에 가격·평단·방향·임계값을 담아 Windows 알림을 구성합니다. |
| 목록 검색 | [StockCatalog.cs](../StockWidget.Core/StockCatalog.cs), [TossClient.cs](../StockWidget/TossClient.cs), [StockSearchWindow.cs](../StockWidget/StockSearchWindow.cs) | 연결을 통해 거래소별 목록을 받고 로컬에서 부분 일치로 검색합니다. 저장 목록 사용과 오류 상태는 검색 화면에서 구분합니다. |
| 설정과 키 보호 | [Models.cs](../StockWidget/Models.cs), [MainWindow.xaml.cs](../StockWidget/MainWindow.xaml.cs), [SecretStore.cs](../StockWidget/SecretStore.cs) | 시세 모드는 nullable `UseLiveQuotes`로 저장합니다. 관심종목 배열의 순서, 알림·고정·화면 모드·배경 알파와 하단바 크기 및 위치는 `settings.json`에 저장합니다. 이전 배포와 같은 Windows 사용자별 DPAPI 형식 및 `credentials.dat`를 사용합니다. 새 키 파일은 암호화한 뒤 교체하고 토큰은 메모리에 둡니다. |

기본 설정 경로는 `%LOCALAPPDATA%\StockWidget`입니다. 시장별 목록은 같은 폴더의 `stock-catalog-KR.json`과 `stock-catalog-US.json`에 저장합니다. `STOCK_WIDGET_DATA_DIR` 환경 변수로 검사 전용 경로를 사용할 수 있습니다. 평단가와 알림 비율은 PC 안에서만 사용합니다.

## 검사 재현

Windows 11 x64에서 .NET 10 SDK를 사용합니다. 창 자동화 검사에는 PowerShell 7(`pwsh`)과 대화형 Windows 데스크톱이 필요합니다. 저장소 루트에서 먼저 배포 폴더와 코어·모의 검색 검사를 준비합니다.

```powershell
dotnet publish StockWidget/StockWidget.csproj -c Release -r win-x64 --self-contained true -o dist/StockWidget-1.0.0-win-x64
dotnet run --project StockWidget.Core.Tests/StockWidget.Core.Tests.csproj -c Release
dotnet run --project StockWidget.SearchChecks/StockWidget.SearchChecks.csproj -c Release
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --mock-connection artifacts/live-ui-verification
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --ranking artifacts/ranking-review
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --chart
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --live-chart artifacts/recent-prices-review
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --holdings artifacts/recent-prices-review
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --won-prices artifacts/recent-prices-review
dotnet run --project StockWidget.VisualChecks/StockWidget.VisualChecks.csproj -c Release -- --recent-prices artifacts/recent-prices-review
```

같은 배포물을 사용하는 창 검사는 순서대로 실행합니다. 캡처 검사 도중에는 마우스와 키보드를 잠시 비워 주세요. 창 검사 스크립트마다 새 작업 폴더에 모의 설정과 목록을 만들며 토스 키가 필요하지 않습니다.

```powershell
pwsh -NoProfile -STA -File StockWidget.LiveUiChecks.ps1 -Exe dist/StockWidget-1.0.0-win-x64/StockWidget.exe -OutputDirectory artifacts/recent-prices-review
```

차트의 Windows 입력과 캡처만 빠르게 재현하려면 같은 스크립트에 `-ChartOnly`를 붙입니다.

| 검사 | 재현 범위와 확인 결과 |
| --- | --- |
| [GAIN 가격 보완](../StockWidget.VisualChecks/RecentPriceChecks.cs) | 초기 현재가·호가, 실패 항목과 HTTP, 최신 유효 최근 체결, 완료 봉 참고, 중복·429·토큰/연결 취소, 소켓 선행·동시각, 원화와 USD 복귀를 모의 검사와 격리 Windows에서 확인합니다. |
| [원화 표시와 미국 종목 초기 시세](../StockWidget.VisualChecks/WonPriceChecks.cs) | 공식 형식의 모의 HTTP·체결로 미국 한 종목의 초기 현재가·호가, 종목 정보 실패, 시간·통화 오류와 뒤늦은 REST 응답, 환율의 유효시간·토큰 전환·401/429/503을 검사합니다. 격리 Windows에서 양 모드, 105/93 알림가, 평단 수정·보유 적용·지우기·한 방향 해제·라벨 겹침·USD 복귀를 비교합니다. |
| [코어](../StockWidget.Core.Tests/Program.cs) | 비대칭 경계, 양방향 급전환 1만 건, 재진입·무효·오래된 값, 단절 복구, 비활성 방향, 수신별 판정과 화면 초당 10회 제한을 검사합니다. |
| [모의 목록 갱신](../StockWidget.SearchChecks/Program.cs) | 첫 조회·갱신·실패 때의 UI 상태와 오래된 목록 재사용을 서버 없이 검사했습니다. |
| [모의 연결과 알림 문구](../StockWidget.VisualChecks/MockConnectionChecks.cs) | 기존 DPAPI 키와 시세 모드, 두 수치의 색, 평단 수정·알림 해제·평단 삭제, 판정 이후 설정이 바뀌었을 때도 원래 값으로 구성되는 제목·본문을 검사합니다. |
| [모의 랭킹과 양쪽 화면](../StockWidget.VisualChecks/RankingChecks.cs) | 모의 HTTP로 소수 비율·시장·통화·종목 매칭, 중복 요청, 늦은 응답, 401·429, 토큰 없음과 만료를 확인합니다. 실제 WPF 카드에서 양쪽 화면 색과 대시, 평단 저장 및 다른 시장의 오류 격리를 확인하며 모의 화면을 캡처합니다. |
| [모의 캔들과 차트](../StockWidget.VisualChecks/ChartChecks.cs) | 수정주가 미적용 요청, 봉 정렬·제외·중복, 토큰 없음·만료·401·429 및 봉 전환 뒤 응답을 확인합니다. 국내·미국의 1분봉·일봉 화면에서 정상 봉 렌더링과 빈 응답·HTTP 실패·봉 검증 실패 구분을 확인합니다. |
| [모의 실시간 차트](../StockWidget.VisualChecks/LiveChartChecks.cs) | 국내·미국 공식 체결 형식, REST 종료 시각 정규화, 세션·공백, 같은 분과 다음 분의 OHLC·현재가·우측 축 라벨, 복구, 거래량·MA와 WebView2 표시를 확인합니다. |
| [보유 종목과 WPF 설정](../StockWidget.VisualChecks/HoldingsChecks.cs) | 공식 계좌 헤더, 단일·복수·빈 계좌, 소수 수량·잘못된 통화·평단, 401/403/429, 지연 응답, 두 진입점, 마지막 슬롯, 파일 잠금 중 저장 실패, 수동 평단·알림, 차트와 재실행을 검사합니다. |
| [최종 배포 UI와 캡처](../StockWidget.LiveUiChecks.ps1) | 실제 밝고 어두운 뒤 창 위에서 빈 플롯 픽셀을 비교하고 70%에서 52%로 바꿀 때 이미 열린 차트가 반응하는지 확인합니다. 두 모드에서 가격·시간축 드래그, 휠 확대, 과거 위치 유지, 최신 복귀, 분봉 키보드 변경과 독립 창 이동·크기를 검사합니다. 기존 검색·알림 저장·종목 순서·시세바 위치·복원도 확인합니다. [캡처와 사용 안내](../README.md) |

### 초기 시세와 원화 표시

[TossClient.Snapshots](../StockWidget/TossClient.cs)는 현재가·종목 정보를 각각 다건 조회하고 개별 호가는 별도로 요청합니다. 종목 정보가 실패하거나 늦어도 유효한 현재가와 호가가 표시됩니다. 가격은 요청 심볼, 시장 통화(KRW/USD), 양수 가격, 오프셋이 있는 시각을 검증합니다. 호가는 REST 응답에 심볼이 없어 요청의 심볼과 응답 통화·시각을 확인합니다. 실시간 체결·호가는 구독 주제에서 시장과 종목을 식별합니다. 기기 시계 차이를 고려해 시세 시각은 현재보다 최대 5초 앞까지 허용합니다. 초기 조회 시각과 첫 체결 대기, 미제공, 가격·통화·시각 검증 실패, HTTP 상태와 응답 형식 오류를 카드와 차트에서 구분합니다. 실제 계정에서 초기 응답이 어떤 항목에서 탈락하는지는 API 응답 상태와 화면 진단으로 확인할 수 있습니다. [토스 REST 시세 명세](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json) · [실시간 명세](https://openapi.tossinvest.com/openapi-docs/latest/asyncapi.json)

유효 시세가 비면 기존 토큰으로 `GET /api/v1/trades?symbol=…&count=5`를 요청합니다. 현재가·호가 조회를 우선하며, 반환 항목을 요청 시장과 심볼에 묶고 양수 가격·통화·오프셋 시각을 검증합니다. 유효 시각이 가장 늦은 값을 ‘최근 체결 조회’로 표시합니다. 최근 체결 요청은 동시에 하나, 시작 간격 최소 1초, 같은 종목의 요청은 1분 이내 중복을 막습니다. MARKET_DATA 요청의 HTTP 429 `Retry-After`는 재연결에서도 공유합니다. 토큰 만료·교체, 연결 취소 또는 조회 중 이미 시세를 확보하면 늦은 응답을 폐기합니다. 같은 시각의 소켓 체결을 REST 조회보다 우선합니다. [QuoteAccumulator](../StockWidget.Core/QuoteAccumulator.cs)

[ChartWindow](../StockWidget/ChartWindow.cs)는 현재가와 최근 체결이 없을 때 이미 읽은 완료 1분봉 또는 이전 거래일의 일봉 종가에 시각 또는 거래일을 붙입니다. 같은 종목의 카드에도 이 참고가가 보입니다. 참고가 때문에 캔들을 추가 호출하지 않습니다. 봉 시각은 체결의 순서 판단에 사용하지 않으며 이전 REST 체결과 봉 참고가는 실시간 봉이나 알림을 만들지 않습니다. 봉 참고가는 내 평단 대비에 사용하지 않습니다.

[ExchangeFeed](../StockWidget/ExchangeFeed.cs)는 연결된 상태에서 관심종목이나 보유 미리보기에 미국 종목이 있으면 현재 유효 토큰으로 `GET /api/v1/exchange-rate?baseCurrency=USD&quoteCurrency=KRW`를 공유합니다. `rate`와 통화쌍, 오프셋이 있는 `validFrom ≤ 현재 < validUntil`을 확인합니다. 유효기간 끝에 다시 조회하며 최소 요청 간격은 15초입니다. 실패·만료 시 USD로 표시하고, 429에는 `Retry-After`를 적용합니다. 헤더가 없으면 1분 동안 쉽니다. 401/403에서 해당 토큰으로 환율 요청을 멈춥니다. 이전 연결이나 토큰의 늦은 결과는 폐기합니다.

현재가·호가·평단·보유 미리보기 및 차트는 같은 환율을 표시 단계에서 적용합니다. 과거 봉에도 현재 참고 환율을 적용합니다. 평단 입력·저장과 알림·수익률 계산, 봉 좌표는 원통화에 유지합니다. [PriceAlert.Boundary](../StockWidget.Core/PriceAlert.cs)는 `평단 × (1 ± 비율/100)`의 양수 기준가를 계산합니다. 해당 방향을 끄거나 평단을 지우거나 하락 100% 이상 등 양수 기준가를 만들 수 없으면 해당 선을 숨깁니다. 평단·임계값·보유 평단을 바꾸면 열린 분봉·일봉의 선과 범례가 갱신됩니다. [차트 표시](../StockWidget/ChartAssets/chart.js)의 축은 표시 통화, 범례와 OHLC는 USD 원가격까지 보여 줍니다. 같은 표시값의 축 라벨은 하나로 두고 범례에 각 가격을 표시합니다. 환율이 달라져도 탐색 중인 기간은 유지합니다.

### 장중 재현과 진단

계정 소유자가 직접 확인하는 간단한 절차는 [전달용 시작 안내](StockWidget-시작-안내.txt)에 있습니다. 아래 EventSource 계측은 현재가와 차트가 다를 때 수신·표시 단계를 확인하는 용도입니다.

이미 연결된 **이 배포본**에서 같은 종목 카드와 1분봉 차트를 함께 엽니다. `다시 조회`를 사용하지 않고 같은 분의 추가 체결과 다음 분의 첫 체결에서 상단·가격축·봉이 함께 갱신되는지 관찰합니다. `dotnet-trace`를 사용할 수 있으면 해당 프로세스 PID로 비밀값이 없는 이벤트를 수집할 수 있습니다.

```powershell
dotnet-trace collect --process-id <PID> --providers StockWidget-Chart --duration 00:02:10 --output chart.nettrace
```

`wire`는 원본 체결의 파싱, `route`는 종목 매칭과 연결 세대, `candle`은 적용 또는 제외 사유, `Frame`과 `presented`는 가격·봉 화면의 발행 번호와 WebView2 확인을 나타냅니다. 같은 시장·심볼에서 거래소 체결 시각, 각 단계의 건수와 시간을 비교합니다. 앱의 분봉 HTTP 상태와 수신·표시·제외 개수로 초기 이력 문제도 구분할 수 있습니다. 캡처나 진단을 공유할 때는 실제 관심종목과 계좌 정보가 드러나는 범위를 확인합니다. [계측 코드](../StockWidget/ChartTrace.cs)

1.0.0은 모의 계좌·보유 데이터, 미국 종목의 초기 조회와 환율, 자동 체결 갱신 및 양쪽 알림가를 검사했습니다. 실제 계좌·장중 시세, Windows 알림 표시, 다중 모니터·혼합 DPI·작업표시줄 자동 숨김 및 WebView2가 없는 별도 PC의 최초 설치는 미확인입니다. [1.0.0 릴리즈 노트](releases/v1.0.0.md)

## 보유 주식으로 위젯 설정

사용자가 연결 설정의 `내 보유 종목으로 설정` 또는 위젯 설정의 `보유 종목 가져오기`를 선택하면 같은 창을 엽니다. [`HoldingsClient`](../StockWidget/HoldingsClient.cs)는 현재 유효한 시세 연결의 토큰으로만 `GET /api/v1/accounts`와 선택한 계좌의 `GET /api/v1/holdings`를 호출합니다. `X-Tossinvest-Account`에는 `accountSeq`를 사용합니다. 토큰 만료·연결 변경·계좌 변경·창 닫기 때 진행 중인 결과는 폐기합니다. 빈 계좌/보유 목록과 실패는 창 안에서 안내합니다. [토스증권 계좌·보유 주식 API](https://openapi.tossinvest.com/openapi-docs/latest/openapi.json)

[`HoldingsWindow`](../StockWidget/HoldingsWindow.cs)에서 계좌 끝 네 자리만 확인하고, 국내·미국 종목의 수량·평단·통화와 신규/기존/충돌을 미리 볼 수 있습니다. 같은 시장·코드는 한 번만 가져옵니다. 서로 충돌하는 중복 응답은 제외합니다. 기존 평단이 비어 있으면 유효한 동일 통화 평단을 채웁니다. 기존 값이 다르면 이전/새 평단과 알림 기준 가격을 표시하고 해당 종목의 평단 교체를 선택할 때만 바꿉니다. 계좌번호·계좌 순번·보유 수량·원본 응답은 설정 파일이나 차트 데이터에 포함하지 않습니다.

[`MainWindow`](../StockWidget/MainWindow.xaml.cs)는 적용 시점의 종목·평단·알림 상태와 50개 한도를 검사합니다. 후보 설정 파일을 한 번 저장하고 성공 후에만 목록·평단선을 갱신합니다. 신규 종목이 추가된 경우만 기존 시세 구독을 한 번 갱신합니다. 저장에 실패하면 기존 설정과 실행 중인 시세 연결을 유지합니다. 이전 `StockWidget-translucent-chart` 배포와 관찰 기록은 보존합니다.

## 전달 파일과 공개 문서

실행 파일은 자체 포함 Windows x64 배포 폴더 전체와 사용 안내를 함께 전달합니다. 공개 문서의 이미지는 예시 시세와 모의 설정으로 찍은 PNG를 사용합니다. 소스와 문서 공개 시 실제 키나 토큰, `credentials.dat`, 개인 `settings.json`과 실사용 계정 정보, 세션 파일, 빌드 중간물, 검사 작업 폴더 전체를 제외합니다. 사용 안내에서 링크한 예시 PNG는 필요한 파일만 개별로 포함합니다.
