// ゼミ進捗報告スライド（2026-12-23）
// 1回目の実験結果と分析。本筋（偏差・所要時間・軌跡・分析）を先に、補足データを後ろに置く。
// 色の意味は全グラフで固定：事前評価は灰色、直後評価は黒、基準線は破線。
// 左右の区別は黒実線（左）と灰色破線（右）。
#set page(width: 297mm, height: 167.6mm, margin: (x: 18mm, top: 13mm, bottom: 9mm), fill: white)
#set text(font: "Noto Sans CJK JP", size: 18.75pt, fill: black, lang: "ja")
#set par(leading: 0.85em)
#set list(spacing: 1.25em)

#let slide-title(t) = {
  text(size: 24pt, weight: "bold")[#t]
  v(4mm)
  line(length: 100%, stroke: 0.7pt + black)
  v(6mm)
}
#let caption(t) = {
  text(size: 14pt)[#t]
  v(3mm)
}

// ---------- 1. 表紙 ----------
#v(30mm)
#text(size: 24pt, weight: "bold")[リアルタイム聴覚フィードバックを用いた\ 車いす推進技能学習の効果検証]
#v(9mm)
#line(length: 100%, stroke: 0.7pt + black)
#v(9mm)
#text(size: 14pt)[
  上山 颯太\
  ゼミ進捗報告　2026年12月23日
]
#pagebreak()

// ---------- 2. 本筋：偏差と所要時間 ----------
#slide-title[偏差と所要時間は直後評価で小さくなった]

#caption[聴覚フィードバック群の参加者1名（n=1）。灰色は事前評価、黒は直後評価。点は各回の値、横線は2回の平均。]
#align(center)[#image("deviation-time.svg", width: 92%)]
#pagebreak()

// ---------- 3. 本筋：走行軌跡 ----------
#slide-title[走行軌跡は基準線の近くを通った]

#caption[線課題の車体位置。破線は基準線、灰色は事前評価、黒は直後評価（n=1）。]
#align(center)[#image("trajectory.svg", width: 78%)]
#pagebreak()

// ---------- 4. 分析 ----------
#slide-title[ただし、効果とはまだ言えない]

- 偏差と所要時間は、どちらも直後評価の方が小さい値になった
- ただし参加者は1名だけであり、繰り返しによる慣れとフィードバックの効果を分けることはできない
- 練習の条件が予定と合っていない部分があり、結果の解釈には注意が要る
- 次回以降、視覚群と追加フィードバックなし群も含めて人数を増やし、群間で比べられる形にする
#pagebreak()

// ---------- 5. 補足：視線 ----------
#slide-title[補足：視線は全試行で記録できた]

#caption[頭部に対する視線方向（左目、中央値と10〜90%範囲）。参加者1名。]
#align(center)[#image("gaze.svg", width: 76%)]
#pagebreak()

// ---------- 6. 補足：質問紙 ----------
#slide-title[補足：負担は身体面と時間面で高かった]

#table(
  columns: (1fr, 1fr),
  stroke: 0.5pt,
  inset: 8pt,
  [項目], [値（0〜100）],
  [精神的要求], [20],
  [身体的要求], [80],
  [時間的圧迫感], [90],
  [作業達成度], [70],
  [努力], [70],
  [不満], [30],
  [VR酔い（別記録）], [50],
)
#v(4mm)
参加者1名の回答である。
#pagebreak()

// ---------- 7. 補足：手首軌跡 ----------
#slide-title[補足：手首の軌跡]

#caption[車体に対する手首位置。黒実線は左手首、灰色破線は右手首。参加者1名、記録全体。]
#align(center)[#image("wrist-trajectory.svg", width: 88%)]
#pagebreak()

// ---------- 8. 補足：手首運動の要約 ----------
#slide-title[補足：手首の前後移動範囲は直後評価で大きくなった]

#caption[事前評価と直後評価の2回平均。黒は左、灰色は右。周期は手首の前後位置のピーク間隔から推定した（n=1）。]
#align(center)[#image("wrist-summary.svg", width: 88%)]
#pagebreak()

// ---------- 9. 補足：車輪速度 ----------
#slide-title[補足：左右の車輪速度差は直後評価で大きくなった]

#caption[左は直後評価・線課題2回目、右は2回平均。黒実線は左車輪、灰色破線は右車輪（n=1）。]
#align(center)[#image("wheel-speed.svg", width: 88%)]
#pagebreak()

// ---------- 10. 補足：表示・理解確認・計時 ----------
#slide-title[補足：表示・理解確認・計時の記録]

#table(
  columns: (1fr, 2.2fr),
  stroke: 0.5pt,
  inset: 8pt,
  [項目], [記録],
  [視覚表示], [聴覚群のため、全13試行で表示は非表示だった],
  [理解確認], [見本提示11件、理解確認3件。回答内容は記録に残っていない],
  [計時], [合図と計時終了を10試行分記録した。所要時間は前出のとおり],
  [自由記述], [「特にありません」],
)
#v(4mm)
参加者1名の記録である。
#pagebreak()

// ---------- 11. 補足：診断・イベント・校正 ----------
#slide-title[補足：記録の品質は保たれていた]

#table(
  columns: (1fr, 2.2fr),
  stroke: 0.5pt,
  inset: 8pt,
  [項目], [記録],
  [フレーム間隔], [中央値は試行ごとに12.7〜13.1 msだった],
  [追跡有効率], [左車輪100%、右車輪99.8%以上、左右手首98.9%以上、車体93.9%以上だった],
  [イベント], [記録開始と終了は各13件。追跡欠測の記録は17件、復帰は17件だった],
  [コース設定], [残差は1.1 cm、3.9 cm、2.8 cmだった],
)
#v(4mm)
参加者1名の記録である。
#pagebreak()

// ---------- 12. 補足：眼球開閉度とフレーム間隔 ----------
#slide-title[補足：眼球開閉度とフレーム間隔]

#caption[左は左目の開閉度が0.5未満だった割合。参加者1名、全13試行。]
#align(center)[#image("openness-diagnostics.svg", width: 88%)]
