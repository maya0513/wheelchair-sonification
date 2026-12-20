[unix]
set shell := ["bash", "-eu", "-o", "pipefail", "-c"]
[windows]
set shell := ["cmd.exe", "/D", "/C"]
set default-list := true

# 開発・検証用。just --list devで一覧を表示
mod dev 'tasks/dev.just'

# ツールとHTC SDKを準備
setup:
    mise install
    mise exec -- node scripts/unity-mcp.mts sync-package
    just dev unity-prepare

# ツールとプロジェクトのスキルを更新し、環境を準備
update:
    mise upgrade
    just setup
    mise exec -- skills update --project --yes
    # skills CLIがClaude Code向けに作る .claude/skills のリンクは使わないため、更新のたびに除去する
    rm -rf .claude

# 実験用PC画面を起動（Wi-Fi設定は変更しない）
start:
    mise exec -- node scripts/experiment-console.mts

# Typstスライドをコンパイル（出力先を省略すると入力ファイルと同名のPDFになる）
# 例: just typc presentations/2026-11-18-zemi-progress/main.typ presentations/2026-11-18-zemi-progress/zemi-progress.pdf
typc src dst=replace(src, ".typ", ".pdf"):
    mise exec -- typst compile {{quote(src)}} {{quote(dst)}}
