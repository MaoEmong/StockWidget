(() => {
    const bridge = window.chrome.webview;
    const target = document.getElementById('chart');
    const ohlc = document.getElementById('ohlc');
    const levels = document.getElementById('levels');
    const studies = document.getElementById('studies');
    const library = window.LightweightCharts;
    const colors = ['#67cba5', '#e8a661', '#78bce7', '#c4a1f2'];
    const windows = [5, 20, 60, 120];
    const up = '#fa6172';
    const down = '#649fff';
    const latestOffset = 4;
    let frame;
    let data = [];
    let indexByTime = new Map();
    let focusIndex = -1;
    const priceLines = new Map();
    let followLatest = true;
    let changingRange = false;
    let paintedRevision = -1;
    let waitingForPaint = false;
    let lastRange = '';

    const usd = new Intl.NumberFormat('ko-KR', { minimumFractionDigits: 2, maximumFractionDigits: 6 });
    const won = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 0 });
    const subWon = new Intl.NumberFormat('ko-KR', { maximumFractionDigits: 4 });
    function formatPrice(value) {
        if (!Number.isFinite(value)) return '—';
        if (frame?.currency === 'USD' && !frame.exchangeRate) return usd.format(value);
        const displayed = value * (frame?.exchangeRate ?? 1);
        return (Math.abs(displayed) < 1 ? subWon : won).format(displayed);
    }

    function addPrice(element, label, value, sample) {
        const item = document.createElement('span');
        if (sample) item.append(sample);
        const unit = frame.currency === 'USD' && !frame.exchangeRate ? ' USD' : '원';
        item.append(`${label} ${formatPrice(value)}${unit}`);
        if (frame.exchangeRate) {
            const original = document.createElement('small');
            original.className = 'native';
            original.textContent = ` (${usd.format(value)} USD)`;
            item.append(original);
        }
        element.append(item);
    }

    function formatTime(time, detailed) {
        const date = new Date(time * 1000);
        if (frame?.daily) return date.toISOString().slice(0, 10);
        return date.toLocaleString('ko-KR', {
            ...(detailed ? { month: '2-digit', day: '2-digit' } : {}),
            hour: '2-digit', minute: '2-digit', hour12: false
        });
    }

    const chart = library.createChart(target, {
        autoSize: true,
        layout: { background: { color: 'transparent' }, textColor: '#edf3f9', attributionLogo: false,
            panes: { separatorColor: '#3c4d5c', separatorHoverColor: '#69849b', enableResize: true } },
        grid: { vertLines: { color: 'rgba(143, 168, 190, 0.21)' }, horzLines: { color: 'rgba(143, 168, 190, 0.21)' } },
        rightPriceScale: { borderColor: '#3c4d5c', scaleMargins: { top: 0.12, bottom: 0.12 }, minimumWidth: 72 },
        timeScale: { borderColor: '#3c4d5c', timeVisible: true, rightOffset: latestOffset, shiftVisibleRangeOnNewBar: false,
            tickMarkFormatter: (time, tick) => frame?.daily ? formatTime(time, false).slice(5) :
                tick <= library.TickMarkType.DayOfMonth ? new Date(time * 1000).toLocaleDateString('ko-KR', { month: 'numeric', day: 'numeric' }) : formatTime(time, false) },
        localization: { locale: 'ko-KR', timeFormatter: time => formatTime(time, true) },
        crosshair: { mode: library.CrosshairMode.Normal, vertLine: { color: '#899eae' }, horzLine: { color: '#899eae' } }
    });
    const prices = chart.addSeries(library.CandlestickSeries, {
        upColor: up, downColor: down, borderUpColor: up, borderDownColor: down,
        wickUpColor: up, wickDownColor: down, lastValueVisible: false, priceLineVisible: false,
        priceFormat: { type: 'custom', minMove: 0.0001, formatter: formatPrice },
        autoscaleInfoProvider: original => {
            const bounds = original();
            if (!bounds?.priceRange || !followLatest || !frame) return bounds;
            const range = bounds.priceRange;
            if (Number.isFinite(frame.price)) {
                range.minValue = Math.min(range.minValue, frame.price);
                range.maxValue = Math.max(range.maxValue, frame.price);
            }
            // Include nearby levels; distant levels are still readable in the legend.
            const lower = range.minValue * 0.85;
            const upper = range.maxValue * 1.15;
            for (const value of [frame.average, frame.risePrice, frame.fallPrice]) {
                if (Number.isFinite(value) && value >= lower && value <= upper) {
                    range.minValue = Math.min(range.minValue, value);
                    range.maxValue = Math.max(range.maxValue, value);
                }
            }
            return bounds;
        }
    });
    const averages = colors.map(color => chart.addSeries(library.LineSeries, {
        color, lineWidth: 1, lastValueVisible: false, priceLineVisible: false, crosshairMarkerVisible: false
    }));
    const volume = chart.addSeries(library.HistogramSeries, {
        priceFormat: { type: 'volume' }, lastValueVisible: false, priceLineVisible: false
    }, 1);
    chart.panes()[0].setStretchFactor(3.5);
    chart.panes()[1].setStretchFactor(1);
    const scale = chart.timeScale();

    function readCandle(row) {
        if (!row || !('open' in row)) { ohlc.textContent = '선택 봉 · —'; return; }
        const label = focusIndex >= 0 ? '선택 봉' : '마지막 봉';
        const time = document.createElement('span');
        time.textContent = `${label} ${formatTime(row.time, true)}${row.partial ? ' · 미완성' : row.running ? ' · 진행 중' : ''}`;
        ohlc.replaceChildren(time);
        for (const [name, value] of [['시가', row.open], ['고가', row.high], ['저가', row.low], ['종가', row.close]]) {
            addPrice(ohlc, name, value);
        }
        const size = document.createElement('span');
        size.textContent = `거래량 ${Number.isFinite(row.volume) ? row.volume.toLocaleString('ko-KR') : '—'}`;
        ohlc.append(size);
    }

    function latest() {
        followLatest = true;
        focusIndex = -1;
        chart.clearCrosshairPosition();
        prices.priceScale().setAutoScale(true);
        // Commit the range immediately so a live data update cannot interrupt a scroll animation.
        scale.scrollToPosition(latestOffset, false);
        readCandle(data.at(-1));
        reportRange(scale.getVisibleLogicalRange());
    }

    chart.subscribeCrosshairMove(({ time }) => {
        focusIndex = indexByTime.get(time) ?? -1;
        readCandle(time === undefined ? data.at(-1) : data[focusIndex]);
    });
    scale.subscribeVisibleLogicalRangeChange(range => {
        if (changingRange || !range || !data.length) return;
        followLatest = range.to >= data.length - 1;
        reportRange(range);
    });

    function reportRange(range) {
        if (!range) return;
        const visible = data.slice(Math.max(0, Math.ceil(range.from)), Math.min(data.length, Math.floor(range.to) + 1))
            .filter(row => 'open' in row);
        if (!visible.length) return;
        const status = { type: 'range', following: followLatest, count: visible.length, first: visible[0].time, last: visible.at(-1).time };
        const key = JSON.stringify(status);
        if (key === lastRange) return;
        lastRange = key;
        bridge.postMessage(status);
    }

    target.addEventListener('keydown', event => {
        const range = scale.getVisibleLogicalRange();
        if (event.key === 'Escape') { bridge.postMessage({ type: 'escape' }); return; }
        if (event.key === 'Home') { event.preventDefault(); latest(); return; }
        if (!range || !data.length) return;
        if (event.key === '+' || event.key === '=' || event.key === '-') {
            event.preventDefault();
            const center = focusIndex >= 0 ? focusIndex : (range.from + range.to) / 2;
            const factor = event.key === '-' ? 1.25 : 0.8;
            scale.setVisibleLogicalRange({ from: center + (range.from - center) * factor, to: center + (range.to - center) * factor });
        }
        if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
        event.preventDefault();
        const direction = event.key === 'ArrowLeft' ? -1 : 1;
        let i = focusIndex >= 0 ? focusIndex + direction : Math.min(data.length - 1, Math.floor(range.to));
        while (data[i] && !('close' in data[i])) i += direction;
        if (!data[i]) return;
        if (i < range.from || i > range.to) scale.setVisibleLogicalRange({ from: range.from + direction * 4, to: range.to + direction * 4 });
        focusIndex = i;
        chart.setCrosshairPosition(data[i].close, data[i].time, prices);
        readCandle(data[i]);
    });

    function showLevels() {
        levels.replaceChildren();
        const usedLabels = new Set();
        const usedPrices = new Set();
        const line = library.LineStyle;
        for (const [key, label, color, style, sample] of [
            ['price', frame.recentTradeLookup ? '최근 체결 조회' : '현재가', frame.stale ? '#a1acb7' : '#31c6b5', line.Solid, 'solid'],
            ['referencePrice', '봉 종가 참고', '#a1acb7', line.Dashed, 'dashed'],
            ['average', '내 평단', '#e8c872', line.Dotted, 'dotted'],
            ['risePrice', '상승 알림가', '#ff8991', line.Dashed, 'dashed'],
            ['fallPrice', '하락 알림가', '#83b5ff', line.LargeDashed, 'dashed']
        ]) {
            const existing = priceLines.get(key);
            const price = frame[key];
            if (!Number.isFinite(price) || price <= 0) {
                if (existing) prices.removePriceLine(existing);
                priceLines.delete(key);
                continue;
            }
            const marker = document.createElement('i');
            marker.style.color = color;
            marker.style.borderTopStyle = sample;
            addPrice(levels, label, price, marker);
            const axisText = formatPrice(price);
            const axisLabelVisible = !usedLabels.has(axisText);
            usedLabels.add(axisText);
            const options = { price, color, title: '', lineWidth: 1, lineStyle: style, axisLabelVisible,
                lineVisible: !usedPrices.has(price) };
            usedPrices.add(price);
            if (existing) existing.applyOptions(options);
            else priceLines.set(key, prices.createPriceLine(options));
        }
    }

    function showStudies(rows) {
        const count = rows.filter(row => Number.isFinite(row.volume)).length;
        studies.textContent = `${frame.demo ? '예시 거래량' : '거래량 · 토스 조회'} ${count ? `${count}봉` : '미제공'}`;
        windows.forEach((width, line) => {
            const span = document.createElement('span');
            span.style.color = colors[line];
            span.textContent = `MA${width}${rows.some(row => Number.isFinite(row.ma?.[line])) ? '' : ' —'}`;
            studies.append(span);
        });
    }

    function update(next) {
        const previous = data;
        const previousRange = scale.getVisibleLogicalRange();
        const previousFocus = previous[focusIndex]?.time;
        const reset = !frame || frame.view !== next.view;
        const currencyChanged = !frame || frame.currency !== next.currency || frame.exchangeRate !== next.exchangeRate;
        frame = next;
        data = next.bars;
        indexByTime = new Map(data.map((row, index) => [row.time, index]));
        changingRange = true;
        try {
            if (currencyChanged) {
                prices.applyOptions({ priceFormat: { type: 'custom', minMove: 0.0001, formatter: formatPrice } });
            }
            if (reset) {
                followLatest = true;
                focusIndex = -1;
                chart.clearCrosshairPosition();
                prices.priceScale().setAutoScale(true);
                scale.applyOptions({ timeVisible: !frame.daily });
            }
            prices.setData(data.map(row => !('open' in row) ? { time: row.time } : {
                time: row.time, open: row.open, high: row.high, low: row.low, close: row.close,
                ...(row.partial || row.running ? { color: 'transparent', borderColor: row.close >= row.open ? up : down } : {})
            }));
            volume.setData(data.map(row => !Number.isFinite(row.volume) ? { time: row.time } : {
                time: row.time, value: row.volume, color: row.close >= row.open ? '#b74756' : '#3975c4'
            }));
            averages.forEach((line, i) => line.setData(data.map(row => Number.isFinite(row.ma?.[i])
                ? { time: row.time, value: row.ma[i] } : { time: row.time })));
            showLevels();
            if ((reset || !previous.length) && data.length) {
                scale.setVisibleLogicalRange({ from: Math.max(-1, data.length - 65), to: data.length + 3 });
            } else if (previousRange && data.length) {
                const oldIndex = Math.max(0, Math.min(previous.length - 1, Math.ceil(previousRange.from)));
                const newIndex = indexByTime.get(previous[oldIndex]?.time);
                const offset = followLatest ? data.length - previous.length : (newIndex ?? oldIndex) - oldIndex;
                scale.setVisibleLogicalRange({ from: previousRange.from + offset, to: previousRange.to + offset });
            }
            focusIndex = reset ? -1 : indexByTime.get(previousFocus) ?? -1;
            readCandle(data[focusIndex] ?? data.at(-1));
            showStudies(data);
        } finally { changingRange = false; }
        reportRange(scale.getVisibleLogicalRange());
        paintedRevision = next.revision;
        if (waitingForPaint) return;
        waitingForPaint = true;
        requestAnimationFrame(() => requestAnimationFrame(() => {
            waitingForPaint = false;
            bridge.postMessage({ type: 'painted', revision: paintedRevision });
        }));
    }

    bridge.addEventListener('message', ({ data: message }) => {
        try {
            if (message.type === 'frame') update(message);
            if (message.type === 'latest') latest();
        } catch (_) { bridge.postMessage({ type: 'error' }); }
    });
    bridge.postMessage({ type: 'ready' });
})();
