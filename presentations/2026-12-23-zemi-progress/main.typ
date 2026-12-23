// ゼミ進捗報告スライド（2026-12-23）
// 1回目の実験結果。本筋（偏差・所要時間・基準線からのずれ）と、質問紙の結果だけを置く。
// 色の意味は全グラフで固定：事前評価は青（#0072B2）、直後評価は朱色（#D55E00）、基準線は黒の破線。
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
#slide-title[偏差と所要時間]

#caption[聴覚フィードバック群の参加者1名（n=1）。青は事前評価、朱色は直後評価。点は各回の値。]
#align(center)[#image("deviation-time.svg", width: 86%)]
#pagebreak()

// ---------- 3. 本筋：走行軌跡 ----------
#slide-title[線課題の走行軌跡]

#caption[線課題を上から見た車体の軌跡。青は事前評価、朱色は直後評価、黒の破線は基準線（n=1）。]
#align(center)[#image("trajectory.svg", width: 70%)]
#pagebreak()

// ---------- 4. 本筋：8の字の走行軌跡 ----------
#slide-title[8の字課題の走行軌跡]

#caption[8の字課題を上から見た車体の軌跡。青は事前評価、朱色は直後評価、黒の破線は基準線（n=1）。事前評価・直後評価とも1周で実施した。]
#align(center)[#image("trajectory-figure8.svg", width: 70%)]
#pagebreak()

// ---------- 5. 本筋：基準線からのずれ ----------
#slide-title[基準線からのずれ]

#caption[線課題で、基準線から左右にどれだけずれたか。0 cmが基準線。青は事前評価、朱色は直後評価（n=1）。]
#align(center)[#image("deviation-course.svg", width: 74%)]
#pagebreak()

// ---------- 6. 質問紙 ----------
#slide-title[NASA-TLXの結果]

#caption[NASA-TLXは、NASAが開発した作業負荷の質問紙である。精神的要求、身体的要求、時間的圧迫感、作業達成度、努力、不満の6項目を0〜100で答える。参加者1名の回答（n=1）。VR酔いはNASA-TLXとは別に記録した。]

#table(
  columns: (1fr, 1fr),
  stroke: 0.5pt,
  inset: 6pt,
  [項目], [値],
  [精神的要求], [20],
  [身体的要求], [80],
  [時間的圧迫感], [90],
  [作業達成度], [70],
  [努力], [70],
  [不満], [30],
)

#v(4mm)
#text(size: 14pt)[VR酔い（0〜100）：50]
