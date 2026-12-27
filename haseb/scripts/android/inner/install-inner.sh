#!/bin/sh
# نصب/به‌روزرسانی حاسب داخل دبیانِ proot روی گوشی اندرویدی (آزمایشی، داده نمونه).
# از Termux با install.sh صدا زده می‌شود؛ اجرای دوباره‌اش امن است (idempotent-ish):
# رازها و دیتابیس موجود دست نمی‌خورند، فقط کد و ساخت‌ها تازه می‌شوند.
set -eu

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

REPO_URL="${HASEB_REPO_URL:-https://github.com/jafaryhouman-sketch/food-erp-demo.git}"
REPO_BRANCH="${HASEB_REPO_BRANCH:-implementation-v0.1}"
DOTNET_CHANNEL="${HASEB_DOTNET_CHANNEL:-10.0}"
NODE_VERSION="${HASEB_NODE_VERSION:-22.14.0}"
ADMIN_USERNAME="${HASEB_ADMIN_USERNAME:-admin}"

case "$(uname -m)" in
    aarch64|arm64) ;;
    *) haseb_die "این بسته برای گوشی ARM64 است؛ معماری فعلی: $(uname -m)" ;;
esac

haseb_log "== ۱/۷ نصب بسته‌های دبیان (PostgreSQL، ابزارها) =="
export DEBIAN_FRONTEND=noninteractive
apt-get update
# نسخه PostgreSQL به نسخه دبیان بستگی دارد (ممکن است ۱۷ نباشد)؛ برای آزمایش کافی است.
apt-get install -y --no-install-recommends \
    ca-certificates curl git python3 postgresql \
    libicu-dev libssl3 zlib1g libstdc++6 libgssapi-krb5-2

haseb_log "== ۲/۷ نصب .NET $DOTNET_CHANNEL (ARM64) =="
if [ -x "$HASEB_ANDROID_APP_HOME/dotnet/dotnet" ]; then
    haseb_log ".NET از قبل نصب است؛ رد شد."
else
    mkdir -p "$HASEB_ANDROID_APP_HOME/dotnet"
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
    sh /tmp/dotnet-install.sh --channel "$DOTNET_CHANNEL" --architecture arm64 \
        --install-dir "$HASEB_ANDROID_APP_HOME/dotnet"
fi
export DOTNET_ROOT="$HASEB_ANDROID_APP_HOME/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

haseb_log "== ۳/۷ نصب Node.js $NODE_VERSION (ARM64، برای ساخت فرانت) =="
# Vite 8 به Node 20.19+ یا 22.12+ نیاز دارد؛ Node خود دبیان ممکن است قدیمی باشد.
if [ -x "$HASEB_ANDROID_APP_HOME/node/bin/node" ]; then
    haseb_log "Node از قبل نصب است؛ رد شد."
else
    node_tar="node-v$NODE_VERSION-linux-arm64.tar.xz"
    curl -fsSL "https://nodejs.org/dist/v$NODE_VERSION/$node_tar" -o "/tmp/$node_tar"
    curl -fsSL "https://nodejs.org/dist/v$NODE_VERSION/SHASUMS256.txt" -o /tmp/SHASUMS256.txt
    (cd /tmp && grep " $node_tar\$" SHASUMS256.txt | sha256sum -c -) \
        || haseb_die "بررسی سلامت فایل Node ناموفق بود؛ نصب متوقف شد."
    mkdir -p "$HASEB_ANDROID_APP_HOME/node"
    tar -xJf "/tmp/$node_tar" -C "$HASEB_ANDROID_APP_HOME/node" --strip-components=1
fi
export PATH="$HASEB_ANDROID_APP_HOME/node/bin:$PATH"

haseb_log "== ۴/۷ دریافت/به‌روزرسانی کد حاسب (شاخه $REPO_BRANCH) =="
if [ -d "$HASEB_ANDROID_REPO/.git" ]; then
    git -C "$HASEB_ANDROID_REPO" fetch --depth 1 origin "$REPO_BRANCH"
    git -C "$HASEB_ANDROID_REPO" checkout -B "$REPO_BRANCH" "origin/$REPO_BRANCH"
else
    git clone --depth 1 --branch "$REPO_BRANCH" "$REPO_URL" "$HASEB_ANDROID_REPO"
fi

haseb_log "== ۵/۷ رازها و دیتابیس =="
mkdir -p "$HASEB_ANDROID_ETC" "$HASEB_ANDROID_DATA" "$HASEB_ANDROID_BACKUP_DIR" \
    "$HASEB_ANDROID_RUN_DIR" "$HASEB_ANDROID_LOG" "$HASEB_ANDROID_APP_HOME"
chmod 700 "$HASEB_ANDROID_ETC"

if [ -f "$HASEB_ANDROID_ENV_FILE" ]; then
    haseb_log "فایل رازها از قبل هست؛ همان حفظ شد (رمزها عوض نشدند)."
else
    # رمز مدیر را خود کاربر انتخاب می‌کند؛ روی صفحه چاپ نمی‌شود.
    admin_password="${HASEB_ADMIN_PASSWORD:-}"
    if [ -z "$admin_password" ]; then
        if [ ! -t 0 ]; then
            haseb_die "برای انتخاب رمز مدیر، نصب را در ترمینال تعاملی اجرا کنید."
        fi
        printf 'نام کاربری مدیر [%s]: ' "$ADMIN_USERNAME"
        read -r typed_user || true
        [ -n "$typed_user" ] && ADMIN_USERNAME="$typed_user"
        while :; do
            printf 'رمز مدیر را انتخاب کنید (دست‌کم ۱۰ نویسه، حرف+رقم؛ دیده نمی‌شود): '
            stty -echo 2>/dev/null || true
            read -r admin_password || true
            stty echo 2>/dev/null || true
            printf '\n'
            printf 'رمز را دوباره وارد کنید: '
            stty -echo 2>/dev/null || true
            read -r admin_password2 || true
            stty echo 2>/dev/null || true
            printf '\n'
            if [ "$admin_password" != "$admin_password2" ]; then
                haseb_log "دو رمز یکی نیستند؛ دوباره تلاش کنید."
                continue
            fi
            case "$admin_password" in
                *[0-9]*) ;;
                *) haseb_log "رمز باید دست‌کم یک رقم داشته باشد."; continue ;;
            esac
            case "$admin_password" in
                *[A-Za-z]*) ;;
                *) haseb_log "رمز باید دست‌کم یک حرف انگلیسی داشته باشد."; continue ;;
            esac
            if [ "${#admin_password}" -lt 10 ]; then
                haseb_log "رمز کوتاه است؛ دست‌کم ۱۰ نویسه لازم است."
                continue
            fi
            break
        done
    fi
    db_password="$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    jwt_key="$(head -c 48 /dev/urandom | od -An -tx1 | tr -d ' \n')"
    # رمز مدیر با تک‌کوتیشن ذخیره می‌شود تا نویسه‌های خاص خرابش نکنند.
    escaped_password="$(printf '%s' "$admin_password" | sed "s/'/'\\\\''/g")"
    umask 077
    {
        printf 'POSTGRES_DB=haseb\n'
        printf 'POSTGRES_USER=haseb\n'
        printf 'POSTGRES_PASSWORD=%s\n' "$db_password"
        printf 'HASEB_JWT_SIGNING_KEY=%s\n' "$jwt_key"
        printf 'HASEB_ADMIN_USERNAME=%s\n' "$ADMIN_USERNAME"
        printf "HASEB_ADMIN_PASSWORD='%s'\n" "$escaped_password"
        printf 'HASEB_WEB_PORT=%s\n' "$HASEB_WEB_PORT"
        printf 'HASEB_API_PORT=%s\n' "$HASEB_API_PORT"
        printf 'HASEB_PG_PORT=%s\n' "$HASEB_PG_PORT"
    } > "$HASEB_ANDROID_ENV_FILE"
    chmod 600 "$HASEB_ANDROID_ENV_FILE"
    unset admin_password admin_password2 db_password jwt_key escaped_password
    haseb_log "فایل رازها ساخته شد (فقط خود گوشی، چاپ نشد): $HASEB_ANDROID_ENV_FILE"
fi
haseb_load_env

PG_BIN="$(haseb_pg_bin)" || haseb_die "PostgreSQL پیدا نشد؛ نصب apt کامل نشده است."
if [ ! -f "$HASEB_ANDROID_PGDATA/PG_VERSION" ]; then
    haseb_log "ساخت دیتابیس تازه..."
    mkdir -p "$HASEB_ANDROID_PGDATA"
    if [ "$(id -u)" = "0" ] && id postgres >/dev/null 2>&1; then
        chown -R postgres:postgres "$HASEB_ANDROID_DATA" "$HASEB_ANDROID_LOG"
    fi
    haseb_as_postgres "'$PG_BIN/initdb' -D '$HASEB_ANDROID_PGDATA' -U '$POSTGRES_USER' --auth-local=trust --auth-host=scram-sha-256 --encoding=UTF8"
    # proot حافظه اشتراکی POSIX ندارد؛ mmap جایگزین لازم است وگرنه PostgreSQL بالا نمی‌آید.
    {
        printf "listen_addresses = '127.0.0.1'\n"
        printf 'port = %s\n' "$HASEB_PG_PORT"
        printf "dynamic_shared_memory_type = 'mmap'\n"
        printf 'max_parallel_workers_per_gather = 0\n'
        printf "unix_socket_directories = '%s'\n" "$HASEB_ANDROID_RUN_DIR"
    } >> "$HASEB_ANDROID_PGDATA/postgresql.conf"
fi

# دیتابیس را برای ساخت مدیر اولیه و مهاجرت‌ها بالا بیاور (start-inner هم همین را می‌کند).
if ! haseb_pg_running; then
    haseb_as_postgres "'$PG_BIN/pg_ctl' -D '$HASEB_ANDROID_PGDATA' -l '$HASEB_ANDROID_LOG/postgres.log' -w start" \
        || haseb_die "PostgreSQL بالا نیامد؛ لاگ: $HASEB_ANDROID_LOG/postgres.log"
fi
# رمز کاربر دیتابیس و خود دیتابیس (اجرای دوباره بی‌ضرر است).
# رمز از فایل راز خوانده می‌شود و در خط فرمان/لاگ چاپ نمی‌شود.
printf "ALTER USER \"%s\" PASSWORD '%s';\n" "$POSTGRES_USER" "$POSTGRES_PASSWORD" \
    | "$PG_BIN/psql" -h "$HASEB_ANDROID_RUN_DIR" -p "$HASEB_PG_PORT" \
        -U "$POSTGRES_USER" -d postgres -v ON_ERROR_STOP=1 -q >/dev/null
if ! "$PG_BIN/psql" -h "$HASEB_ANDROID_RUN_DIR" -p "$HASEB_PG_PORT" \
    -U "$POSTGRES_USER" -d postgres -tAc \
    "SELECT 1 FROM pg_database WHERE datname='$POSTGRES_DB'" </dev/null | grep -q 1; then
    "$PG_BIN/createdb" -h "$HASEB_ANDROID_RUN_DIR" -p "$HASEB_PG_PORT" \
        -U "$POSTGRES_USER" "$POSTGRES_DB" </dev/null
fi

haseb_log "== ۶/۷ ساخت API (ممکن است روی گوشی چند دقیقه طول بکشد) =="
dotnet publish "$HASEB_ANDROID_REPO/haseb/backend/Haseb.Api/Haseb.Api.csproj" \
    -c Release -o "$HASEB_ANDROID_APP_HOME/api" --nologo

haseb_log "== ۷/۷ ساخت فرانت =="
cd "$HASEB_ANDROID_REPO/haseb/frontend"
npm ci --no-audit --no-fund
NODE_OPTIONS="--max-old-space-size=2048" npm run build
mkdir -p "$HASEB_ANDROID_APP_HOME/web"
cp -R dist/. "$HASEB_ANDROID_APP_HOME/web/"
cp "$SCRIPT_DIR/serve.py" "$HASEB_ANDROID_APP_HOME/serve.py"

haseb_log ""
haseb_log "نصب تمام شد. حالا در Termux این را اجرا کنید:"
haseb_log "  sh ~/food-erp-demo/haseb/scripts/android/start.sh"
haseb_log "یادآوری: این سرور آزمایشی است؛ فقط داده نمونه، فقط شبکه محلی."
