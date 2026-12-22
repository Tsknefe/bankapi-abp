// BankApiAbp yük testi (k6).
//
// Senaryolar:
//   spread : sabit hızda (RATE istek/sn) farklı hesap çiftleri arasında transfer — kilit çekişmesi az.
//   hot    : HOT_VUS sanal kullanıcı aynı anda AYNI hesaptan transfer yapar — kilit çekişmesi en yüksek.
//   reads  : hesap listesi okuma (Redis cache).
// Her transferin bir kısmı aynı Idempotency-Key ile tekrar gönderilir (REPLAY_RATIO);
// tekrarın aynı sonucu döndürmesi ve parayı ikinci kez hareket ettirmemesi beklenir.
//
// Test sonunda doğruluk kontrolü:
//   * Test hesaplarının toplam bakiyesi değişmemiş olmalı (para yoktan var olmadı / kaybolmadı).
//   * Hiçbir bakiye negatife düşmemiş olmalı.
//   * Ledger mutabakatı test hesapları için temiz çıkmalı.
//
// Çalıştırma:  k6 run loadtest/transfers.js
// Not: "hot" senaryosunda hesap kilidi 10 sn içinde alınamazsa API 409 ACCOUNT_BUSY döner;
// bu beklenen bir geri çevirmedir ve ayrı sayılır.
// Ortam değişkenleri: BASE_URL, USERNAME, PASSWORD, ACCOUNTS, RATE, DURATION, HOT_VUS, HOT_DURATION, REPLAY_RATIO

import http from 'k6/http';
import { check, fail } from 'k6';
import { Counter } from 'k6/metrics';

const BASE = __ENV.BASE_URL || 'http://localhost:8080';
const USERNAME = __ENV.USERNAME || 'admin';
const PASSWORD = __ENV.PASSWORD || 'Admin123*';
const ACCOUNTS = Number(__ENV.ACCOUNTS || 20);
const RATE = Number(__ENV.RATE || 50);
const DURATION = __ENV.DURATION || '60s';
const HOT_VUS = Number(__ENV.HOT_VUS || 20);
const HOT_DURATION = __ENV.HOT_DURATION || '30s';
const REPLAY_RATIO = Number(__ENV.REPLAY_RATIO || 0.05);
const INITIAL_BALANCE = 1000000;
const AMOUNT = 1;

const transfersOk = new Counter('transfers_ok');
const transfersBusy = new Counter('transfers_busy');        // hesap kilidi alınamadı (beklenen geri çevirme)
const transfersError = new Counter('transfers_error');      // beklenmeyen hata
const replaysOk = new Counter('idempotent_replays_ok');
const replaysBad = new Counter('idempotent_replays_bad');

function parseDurationSeconds(d) {
    const m = /^(\d+)(s|m)$/.exec(d);
    if (!m) return 60;
    return Number(m[1]) * (m[2] === 'm' ? 60 : 1);
}

const spreadSeconds = parseDurationSeconds(DURATION);

export const options = {
    setupTimeout: '120s',
    summaryTrendStats: ['avg', 'min', 'med', 'max', 'p(90)', 'p(95)', 'p(99)'],
    teardownTimeout: '120s',
    scenarios: {
        spread: {
            executor: 'constant-arrival-rate',
            exec: 'spread',
            rate: RATE,
            timeUnit: '1s',
            duration: DURATION,
            preAllocatedVUs: Math.max(20, RATE),
            maxVUs: Math.max(100, RATE * 4),
        },
        reads: {
            executor: 'constant-arrival-rate',
            exec: 'reads',
            rate: RATE,
            timeUnit: '1s',
            duration: DURATION,
            preAllocatedVUs: 10,
            maxVUs: 50,
        },
        hot: {
            executor: 'constant-vus',
            exec: 'hot',
            vus: HOT_VUS,
            duration: HOT_DURATION,
            startTime: `${spreadSeconds + 5}s`,
        },
    },
    thresholds: {
        // Eşikler aynı zamanda özet raporunda senaryo bazında metrik görünmesini sağlar.
        // Gecikme eşikleri bilgi amaçlı geniştir; testi düşüren, doğruluk eşikleridir.
        'http_req_duration{scenario:spread}': ['p(95)<60000'],
        'http_req_duration{scenario:hot}': ['p(95)<60000'],
        'http_req_duration{scenario:reads}': ['p(95)<60000'],
        'http_req_failed{scenario:reads}': ['rate<0.01'],
        'transfers_error': ['count==0'],
        'idempotent_replays_bad': ['count==0'],
        'checks{check:money_conserved}': ['rate==1'],
        'checks{check:no_negative_balance}': ['rate==1'],
        'checks{check:ledger_reconciled}': ['rate==1'],
    },
};

// ---------- kimlik numaraları (sunucu doğruluyor) ----------

function randomDigits(n) {
    let s = '';
    for (let i = 0; i < n; i++) s += Math.floor(Math.random() * 10);
    return s;
}

function newTckn() {
    const d = [1 + Math.floor(Math.random() * 9)];
    for (let i = 0; i < 8; i++) d.push(Math.floor(Math.random() * 10));
    const odd = d[0] + d[2] + d[4] + d[6] + d[8];
    const even = d[1] + d[3] + d[5] + d[7];
    const d10 = (((odd * 7 - even) % 10) + 10) % 10;
    d.push(d10);
    const d11 = d.reduce((a, b) => a + b, 0) % 10;
    d.push(d11);
    return d.join('');
}

function mod97(numeric) {
    let rem = 0;
    for (const ch of numeric) rem = (rem * 10 + Number(ch)) % 97;
    return rem;
}

function newTrIban() {
    const bban = '99999' + '0' + randomDigits(16); // banka kodu + rezerv + hesap no (22 hane)
    // TR = 29 27, kontrol basamakları için "00" ile hesaplanır
    const check = 98 - mod97(bban + '2927' + '00');
    return 'TR' + String(check).padStart(2, '0') + bban;
}

// ---------- HTTP yardımcıları ----------

function authHeaders(token, extra) {
    return Object.assign({ Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' }, extra || {});
}

function uuid() {
    return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
        const r = (Math.random() * 16) | 0;
        return (c === 'x' ? r : (r & 0x3) | 0x8).toString(16);
    });
}

function getToken() {
    const res = http.post(`${BASE}/connect/token`, {
        grant_type: 'password',
        client_id: 'BankApiAbp_Swagger',
        username: USERNAME,
        password: PASSWORD,
        scope: 'BankApiAbp',
    });
    if (res.status !== 200) fail(`token alınamadı: ${res.status} ${res.body}`);
    return res.json('access_token');
}

function postJson(url, token, body, tags) {
    return http.post(url, JSON.stringify(body), { headers: authHeaders(token), tags });
}

function getBalances(token, accountIds) {
    const out = {};
    for (const id of accountIds) {
        const res = http.get(`${BASE}/api/app/banking/account-summary/${id}`, { headers: authHeaders(token), tags: { name: 'verify' } });
        if (res.status !== 200) fail(`bakiye okunamadı: ${res.status} ${res.body}`);
        const j = res.json();
        out[id] = Number(j.balance !== undefined ? j.balance : j.currentBalance);
    }
    return out;
}

// ---------- setup: test hesapları ----------

export function setup() {
    const token = getToken();

    const customer = postJson(`${BASE}/api/app/banking/customer`, token, {
        name: `Load Test ${uuid()}`,
        tcNo: newTckn(),
        birthDate: '1990-01-01',
        birthPlace: 'Eskisehir',
    }, { name: 'setup' });
    if (customer.status !== 200) fail(`müşteri oluşturulamadı: ${customer.status} ${customer.body}`);
    const customerId = customer.json('id');

    const accounts = [];
    for (let i = 0; i < ACCOUNTS; i++) {
        const res = postJson(`${BASE}/api/app/banking/account`, token, {
            customerId,
            name: `Load ${i}`,
            iban: newTrIban(),
            accountType: 1,
            initialBalance: INITIAL_BALANCE,
        }, { name: 'setup' });
        if (res.status !== 200) fail(`hesap oluşturulamadı: ${res.status} ${res.body}`);
        accounts.push(res.json('id'));
    }

    const balances = getBalances(token, accounts);
    const total = Object.values(balances).reduce((a, b) => a + b, 0);

    return { token, accounts, total };
}

// ---------- transfer ----------

function transfer(data, from, to, scenario) {
    const key = uuid();
    const body = JSON.stringify({ fromAccountId: from, toAccountId: to, amount: AMOUNT, description: `k6 ${scenario}` });
    const params = { headers: authHeaders(data.token, { 'Idempotency-Key': key }), tags: { name: 'transfer' } };

    const res = http.post(`${BASE}/api/app/banking/transfer`, body, params);

    if (res.status === 200) {
        transfersOk.add(1, { scenario });

        if (Math.random() < REPLAY_RATIO) {
            const replay = http.post(`${BASE}/api/app/banking/transfer`, body,
                { headers: params.headers, tags: { name: 'transfer_replay' } });
            const same = replay.status === 200 && replay.json('transactionOutId') === res.json('transactionOutId');
            (same ? replaysOk : replaysBad).add(1);
        }
        return;
    }

    // Aynı hesapta yoğun çekişmede dağıtık kilit 10 sn içinde alınamazsa istek geri çevrilir;
    // bu bir hata değil, sistemin kendini korumasıdır. Para hareket etmez.
    let code = '';
    try {
        code = res.json('error.code') || '';
    } catch (e) {
        code = '';
    }
    if (res.status === 409 && code === 'ACCOUNT_BUSY') {
        transfersBusy.add(1, { scenario });
        return;
    }

    transfersError.add(1, { scenario });
    if (loggedErrors < 5) {
        loggedErrors++;
        console.error(`transfer hatası ${res.status}: ${(res.body || '').substring(0, 300)}`);
    }
}

let loggedErrors = 0;

function pickPair(accounts, fixedFrom) {
    const from = fixedFrom || accounts[Math.floor(Math.random() * accounts.length)];
    let to = from;
    while (to === from) to = accounts[Math.floor(Math.random() * accounts.length)];
    return [from, to];
}

export function spread(data) {
    const [from, to] = pickPair(data.accounts);
    transfer(data, from, to, 'spread');
}

export function hot(data) {
    const [from, to] = pickPair(data.accounts, data.accounts[0]);
    transfer(data, from, to, 'hot');
}

export function reads(data) {
    const res = http.get(`${BASE}/api/app/banking/my-accounts`, { headers: authHeaders(data.token), tags: { name: 'my_accounts' } });
    check(res, { 'reads 200': (r) => r.status === 200 });
}

// ---------- teardown: doğruluk ----------

export function teardown(data) {
    const token = getToken();
    const balances = getBalances(token, data.accounts);
    const total = Object.values(balances).reduce((a, b) => a + b, 0);

    check(total, { money_conserved: (t) => Math.abs(t - data.total) < 0.0001 });
    check(balances, { no_negative_balance: (b) => Object.values(b).every((x) => x >= 0) });

    const rec = http.post(`${BASE}/api/app/reconciliation/run`, null, { headers: authHeaders(token), tags: { name: 'verify' } });
    let ourIssues = -1;
    if (rec.status === 200) {
        const ids = new Set(data.accounts);
        ourIssues = rec.json('issues').filter((i) => ids.has(i.accountId)).length;
    }
    check(ourIssues, { ledger_reconciled: (n) => n === 0 });

    console.log(`Toplam bakiye: başlangıç=${data.total} bitiş=${total}; mutabakat sorunu (test hesapları)=${ourIssues}`);
}

// ---------- özet ----------

function fmt(v, digits) {
    return v === undefined || v === null ? '-' : Number(v).toFixed(digits === undefined ? 0 : digits);
}

export function handleSummary(data) {
    const m = data.metrics;
    const v = (name, field) => (m[name] && m[name].values ? m[name].values[field] : undefined);
    const dur = (scenario) => `http_req_duration{scenario:${scenario}}`;

    const spreadOk = v('transfers_ok', 'count') || 0;
    const lines = [];
    lines.push('## Yük testi sonucu');
    lines.push('');
    lines.push(`Ayarlar: ${ACCOUNTS} hesap, spread ${RATE} istek/sn × ${DURATION}, hot ${HOT_VUS} eşzamanlı kullanıcı × ${HOT_DURATION}, tekrar oranı ${REPLAY_RATIO}`);
    lines.push('');
    lines.push('| Senaryo | p50 (ms) | p95 (ms) | p99 (ms) | maks (ms) |');
    lines.push('|---|---|---|---|---|');
    for (const s of ['spread', 'hot', 'reads']) {
        lines.push(`| ${s} | ${fmt(v(dur(s), 'med'))} | ${fmt(v(dur(s), 'p(95)'))} | ${fmt(v(dur(s), 'p(99)'))} | ${fmt(v(dur(s), 'max'))} |`);
    }
    lines.push('');
    lines.push('| Sayaç | Değer |');
    lines.push('|---|---|');
    lines.push(`| Başarılı transfer (toplam) | ${fmt(spreadOk)} |`);
    lines.push(`| Başarılı transfer/sn (ortalama) | ${fmt(v('transfers_ok', 'rate'), 1)} |`);
    lines.push(`| Kilit alınamadığı için geri çevrilen | ${fmt(v('transfers_busy', 'count') || 0)} |`);
    lines.push(`| Beklenmeyen hata | ${fmt(v('transfers_error', 'count') || 0)} |`);
    lines.push(`| Idempotent tekrar (doğru / yanlış) | ${fmt(v('idempotent_replays_ok', 'count') || 0)} / ${fmt(v('idempotent_replays_bad', 'count') || 0)} |`);
    lines.push(`| Para korunumu / negatif bakiye yok / mutabakat temiz | ${passed(m, 'money_conserved')} / ${passed(m, 'no_negative_balance')} / ${passed(m, 'ledger_reconciled')} |`);
    lines.push('');

    const md = lines.join('\n');
    return {
        stdout: md + '\n',
        'loadtest/summary.md': md + '\n',
        'loadtest/summary.json': JSON.stringify(data, null, 2),
    };
}

function passed(metrics, checkName) {
    const sub = metrics[`checks{check:${checkName}}`];
    if (!sub || !sub.values) return '?';
    return sub.values.rate === 1 ? '✅' : '❌';
}
