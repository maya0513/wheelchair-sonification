# 補助スクリプト

実施者向けは[ルートjustfile](../justfile)の`setup`・`update`・`start`、開発・検証・ビルド・公開は[tasks/dev.just](../tasks/dev.just)。`just --list dev`で開発用コマンドを表示する。使い方は[開発資料](../docs/development/README.md)へ集約する。

| 入口 | 役割 |
|---|---|
| `just dev docs-check` | Markdownの参照先・見出し、文献一覧とBibTeX、保存PDFのSHA-256を検査 |
| `just dev check` | Nodeのスクリプト・時計・HTTP・保存・配布のテスト。実Releaseは作らない |
| `unity.sh` | Editor起動・コンパイル・Edit/Play Mode・Linux合成入力版 |
| `unity-xr-sdk.mts` | HTC SDKの固定URL・ハッシュ・キャッシュ検証 |
| `unity-release.mts` | 署名付きAPK、ARM64／XR／権限／ライセンス・更新署名の検証 |
| `github-apk-release.mts` | push済みのクリーンなソースからAPKをビルドし、DraftへAPK一件だけを添付して公開 |
| `android-signing.mts` | ローカル鍵の初回作成・読込み。秘密は出力しない |
| `unity-preview.mts` | 共通Unity UIのPNG・WAV・閲覧HTML |
| `console-preview.mts` | 実ブラウザーのPNG・切り出し・閲覧HTML |
| `console-preview-fixture.mts` | 画像検証専用の模擬機器。配布コンソールには含めない |
| `experiment-console.mts` / `console/` | オフラインの手動操作・PC時計・回答保存 |
| `console-integration.mts` | Unity合成入力とPCの短時間結合確認／任意の継続確認 |
| `console-validation.mts` | 継続確認の成功証拠がある場合だけ採用。未実施でも公開を妨げない |
| `console-packaging.mts` | ローカル確認用ZIPの作成。Release公開からは呼ばない |
| `unity-results.py` | NUnit XMLの失敗・件数・空結果の検査 |
| `line-deviation.mts` | 線課題のズレ解析。マーカー3点からの座標変換、区間別集計、ほぼ停止の計数 |
| `unity-state.mts` | バッチ実行後にUnity設定・動的フォントの変更を戻す |
| `unity-mcp.mts` | MCPサーバーとUnityパッケージの版合わせ、任意のEditor接続 |

ローカル回収先は既定で`~/Documents/wheelchair-sonification-data/`。テストの合成記録は`.local/`と一時ディレクトリへ分離する。準備の3秒と訓練・休憩の1分は固定時計で確認し、実時間待機を通常のテストに持ち込まない。`just dev experiment-soak`の90分耐久試験は来訪30分とは別の任意確認。
