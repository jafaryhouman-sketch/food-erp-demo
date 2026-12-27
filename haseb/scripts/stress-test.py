#!/usr/bin/env python3
"""حاسب — تست فشار/بار قابل پیکربندی (فقط با کتابخانه‌ی استاندارد پایتون)

سناریوها (هر کدام هم‌زمان و با تعداد درخواست مشخص):
  health    GET  /health/ready                  (بدون ورود)
  login     POST /api/v1/auth/login             (توجه: محدودیت نرخ ورود
            ۱۰ درخواست/دقیقه/IP است؛ 429ها جدا شمرده می‌شوند و خطای
            سرور نیستند — برای سنجش ظرفیت واقعی ورود، از چند IP یا با
            فاصله اجرا کنید)
  products  GET  /api/v1/products?page=1&pageSize=50
  orders    GET  /api/v1/orders?page=1&pageSize=50
  pos       GET  /api/v1/pos/products           (خواندنی؛ فروش واقعی
            ساخته نمی‌شود تا تست، داده‌ی عملیاتی جعلی تولید نکند)
  report    GET  /api/v1/finance/reports/sales  (گزارش سنگین‌تر)

خروجی برای هر سناریو و در مجموع: تعداد درخواست، موفق/خطا (به تفکیک
کد وضعیت)، throughput (درخواست/ثانیه)، و تأخیر min/mean/p50/p95/p99/max
به میلی‌ثانیه. با --json همان اعداد ماشین‌خوان چاپ می‌شود.

مثال‌ها:
  HASEB_STRESS_PASSWORD='...' python3 scripts/stress-test.py \
      --base-url http://127.0.0.1:8080 --username admin \
      --concurrency 20 --requests 500
  python3 scripts/stress-test.py --scenarios health,products \
      --concurrency 50 --duration 60

هشدار: روی سرور تولیدیِ در حال کار اجرا نکنید؛ روی محیط آزمایشی با
داده‌ی نزدیک به واقعی (حجم رکورد مشابه) اجرا کنید. رمز فقط از متغیر
محیطی HASEB_STRESS_PASSWORD خوانده می‌شود و چاپ نمی‌شود.
"""
from __future__ import annotations

import argparse
import concurrent.futures
import json
import math
import os
import statistics
import sys
import time
import urllib.error
import urllib.request

SCENARIOS = ("health", "login", "products", "orders", "pos", "report")
AUTH_SCENARIOS = {"products", "orders", "pos", "report"}


def http_request(method: str, url: str, token: str | None = None,
                 body: dict | None = None, timeout: float = 30.0):
    """یک درخواست؛ برمی‌گرداند (کد وضعیت، میلی‌ثانیه، بدنه‌ی JSON یا None)."""
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(url, data=data, method=method)
    req.add_header("Accept", "application/json")
    if data is not None:
        req.add_header("Content-Type", "application/json")
    if token:
        req.add_header("Authorization", f"Bearer {token}")
    start = time.perf_counter()
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            payload = resp.read()
            status = resp.status
    except urllib.error.HTTPError as exc:
        payload = exc.read() if exc.fp else b""
        status = exc.code
    except (urllib.error.URLError, TimeoutError, OSError):
        return 0, (time.perf_counter() - start) * 1000.0, None
    elapsed_ms = (time.perf_counter() - start) * 1000.0
    parsed = None
    if payload:
        try:
            parsed = json.loads(payload)
        except (ValueError, UnicodeDecodeError):
            parsed = None
    return status, elapsed_ms, parsed


def percentile(sorted_values: list[float], pct: float) -> float:
    if not sorted_values:
        return 0.0
    rank = max(1, math.ceil(pct / 100.0 * len(sorted_values)))
    return sorted_values[min(rank, len(sorted_values)) - 1]


def summarize(name: str, results: list[tuple[int, float]], wall_seconds: float) -> dict:
    latencies = sorted(ms for _, ms in results)
    by_status: dict[str, int] = {}
    for status, _ in results:
        key = str(status) if status else "network_error"
        by_status[key] = by_status.get(key, 0) + 1
    ok = sum(1 for status, _ in results if 200 <= status < 300)
    rate_limited = by_status.get("429", 0)
    errors = len(results) - ok - rate_limited
    return {
        "scenario": name,
        "requests": len(results),
        "ok": ok,
        "rate_limited_429": rate_limited,
        "errors": errors,
        "error_rate_percent": round(100.0 * errors / len(results), 2) if results else 0.0,
        "by_status": by_status,
        "wall_seconds": round(wall_seconds, 3),
        "throughput_rps": round(len(results) / wall_seconds, 2) if wall_seconds > 0 else 0.0,
        "latency_ms": {
            "min": round(latencies[0], 2) if latencies else 0.0,
            "mean": round(statistics.fmean(latencies), 2) if latencies else 0.0,
            "p50": round(percentile(latencies, 50), 2),
            "p95": round(percentile(latencies, 95), 2),
            "p99": round(percentile(latencies, 99), 2),
            "max": round(latencies[-1], 2) if latencies else 0.0,
        },
    }


def scenario_call(name: str, base: str, token: str | None,
                  username: str, password: str, timeout: float):
    if name == "health":
        return http_request("GET", f"{base}/health/ready", timeout=timeout)[:2]
    if name == "login":
        return http_request(
            "POST", f"{base}/api/v1/auth/login",
            body={"username": username, "password": password},
            timeout=timeout)[:2]
    if name == "products":
        return http_request(
            "GET", f"{base}/api/v1/products?page=1&pageSize=50",
            token=token, timeout=timeout)[:2]
    if name == "orders":
        return http_request(
            "GET", f"{base}/api/v1/orders?page=1&pageSize=50",
            token=token, timeout=timeout)[:2]
    if name == "pos":
        return http_request(
            "GET", f"{base}/api/v1/pos/products", token=token,
            timeout=timeout)[:2]
    if name == "report":
        return http_request(
            "GET", f"{base}/api/v1/finance/reports/sales?groupBy=day",
            token=token, timeout=timeout)[:2]
    raise ValueError(name)


def run_scenario(name: str, args, token: str | None) -> dict:
    results: list[tuple[int, float]] = []
    start = time.perf_counter()
    deadline = start + args.duration if args.duration else None
    total = args.requests
    # در حالت مدت‌دار، دسته‌دسته می‌فرستیم تا وقتی مهلت تمام شود.
    sent = 0
    with concurrent.futures.ThreadPoolExecutor(
            max_workers=args.concurrency) as pool:
        while True:
            if deadline is not None:
                if time.perf_counter() >= deadline:
                    break
                batch = args.concurrency * 4
            else:
                if sent >= total:
                    break
                batch = min(args.concurrency * 4, total - sent)
            futures = [
                pool.submit(scenario_call, name, args.base_url, token,
                            args.username, args.password, args.timeout)
                for _ in range(batch)
            ]
            sent += batch
            for future in concurrent.futures.as_completed(futures):
                results.append(future.result())
            if deadline is None and sent >= total:
                break
    wall = time.perf_counter() - start
    return summarize(name, results, wall)


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Haseb stress/load test (health/login/products/orders/POS/report)")
    parser.add_argument("--base-url", default="http://127.0.0.1:8080",
                        help="نشانی API (پیش‌فرض http://127.0.0.1:8080)")
    parser.add_argument("--username", default="admin")
    parser.add_argument("--scenarios", default=",".join(SCENARIOS),
                        help=f"فهرست جدا با ویرگول از: {','.join(SCENARIOS)}")
    parser.add_argument("--concurrency", type=int, default=10,
                        help="کاربران/درخواست هم‌زمان (پیش‌فرض 10)")
    parser.add_argument("--requests", type=int, default=200,
                        help="درخواست هر سناریو (پیش‌فرض 200)")
    parser.add_argument("--duration", type=float, default=0,
                        help="به‌جای تعداد، هر سناریو این چند ثانیه اجرا شود")
    parser.add_argument("--timeout", type=float, default=30.0)
    parser.add_argument("--json", action="store_true",
                        help="خروجی فقط JSON ماشین‌خوان")
    args = parser.parse_args()
    args.base_url = args.base_url.rstrip("/")
    args.password = os.environ.get("HASEB_STRESS_PASSWORD", "")

    scenarios = [s.strip() for s in args.scenarios.split(",") if s.strip()]
    unknown = [s for s in scenarios if s not in SCENARIOS]
    if unknown:
        print(f"سناریوی ناشناخته: {', '.join(unknown)}", file=sys.stderr)
        return 2
    if args.concurrency < 1 or args.requests < 1:
        print("concurrency و requests باید مثبت باشند.", file=sys.stderr)
        return 2

    needs_auth = bool(AUTH_SCENARIOS & set(scenarios)) or "login" in scenarios
    token = None
    if needs_auth:
        if not args.password:
            print("رمز را در متغیر محیطی HASEB_STRESS_PASSWORD بدهید "
                  "(در خط فرمان نوشته نمی‌شود).", file=sys.stderr)
            return 2
        status, _, body = http_request(
            "POST", f"{args.base_url}/api/v1/auth/login",
            body={"username": args.username, "password": args.password},
            timeout=args.timeout)
        if status != 200 or not body or not body.get("accessToken"):
            print(f"ورود اولیه ناموفق بود (کد {status})؛ تست شروع نشد. "
                  "نام کاربری/رمز و بالا بودن API را بررسی کنید.",
                  file=sys.stderr)
            return 1
        token = body["accessToken"]

    summaries = []
    overall_start = time.perf_counter()
    for name in scenarios:
        summaries.append(run_scenario(name, args, token))
    overall_wall = time.perf_counter() - overall_start

    total_requests = sum(s["requests"] for s in summaries)
    total_errors = sum(s["errors"] for s in summaries)
    report = {
        "base_url": args.base_url,
        "concurrency": args.concurrency,
        "requests_per_scenario": None if args.duration else args.requests,
        "duration_seconds_per_scenario": args.duration or None,
        "scenarios": summaries,
        "overall": {
            "requests": total_requests,
            "errors": total_errors,
            "error_rate_percent": round(
                100.0 * total_errors / total_requests, 2) if total_requests else 0.0,
            "wall_seconds": round(overall_wall, 3),
            "throughput_rps": round(
                total_requests / overall_wall, 2) if overall_wall > 0 else 0.0,
        },
        "notes": [
            "login is rate-limited to 10/min/IP by design; 429s are "
            "counted separately and are not server errors.",
            "POS scenario is read-only (product list); it does not "
            "create sales or move stock.",
        ],
    }

    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
    else:
        print(f"هدف: {args.base_url} | هم‌زمانی: {args.concurrency} | "
              + (f"مدت هر سناریو: {args.duration} ثانیه" if args.duration
                 else f"درخواست هر سناریو: {args.requests}"))
        header = (f"{'scenario':<10} {'req':>6} {'ok':>6} {'429':>5} "
                  f"{'err':>5} {'err%':>6} {'rps':>9} {'p50ms':>9} "
                  f"{'p95ms':>9} {'p99ms':>9} {'maxms':>9}")
        print(header)
        print("-" * len(header))
        for s in summaries:
            lat = s["latency_ms"]
            print(f"{s['scenario']:<10} {s['requests']:>6} {s['ok']:>6} "
                  f"{s['rate_limited_429']:>5} {s['errors']:>5} "
                  f"{s['error_rate_percent']:>6} {s['throughput_rps']:>9} "
                  f"{lat['p50']:>9} {lat['p95']:>9} {lat['p99']:>9} "
                  f"{lat['max']:>9}")
            print(f"           by_status={s['by_status']} "
                  f"mean={lat['mean']}ms min={lat['min']}ms "
                  f"wall={s['wall_seconds']}s")
        o = report["overall"]
        print(f"مجموع: {o['requests']} درخواست، {o['errors']} خطا "
              f"({o['error_rate_percent']}٪)، {o['throughput_rps']} درخواست/ثانیه "
              f"در {o['wall_seconds']} ثانیه")
        print("توجه: ورود محدودیت نرخ ۱۰/دقیقه/IP دارد؛ 429 خطای سرور نیست. "
              "سناریوی POS فقط خواندنی است و فروشی نمی‌سازد.")
    return 1 if total_errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
