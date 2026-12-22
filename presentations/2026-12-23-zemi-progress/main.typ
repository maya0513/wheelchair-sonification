// ゼミ進捗報告スライド（2026-12-23）グラフ入り案
// 1回目の実験結果と分析。元の3枚版は変更していない。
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

// ---------- 2. 結果：偏差と所要時間 ----------
#slide-title[1回目の実験結果]

聴覚フィードバック群の参加者1名。点は各回の値、横線は2回の平均。
#v(3mm)
#align(center)[#image("deviation-time.svg", width: 92%)]
#pagebreak()

// ---------- 3. 走行軌跡 ----------
#slide-title[線課題の走行軌跡]

破線は基準線、灰色は事前評価、黒は直後評価。
#v(2mm)
#align(center)[#image("trajectory.svg", width: 78%)]
#pagebreak()

// ---------- 4. 視線と質問紙 ----------
#slide-title[視線と質問紙]

#align(center)[#image("gaze.svg", width: 70%)]
#v(2mm)
質問紙では、身体的要求80、時間的圧迫感90、VR酔い50だった。視線は全試行で記録できていた。
#pagebreak()

// ---------- 5. 分析 ----------
#slide-title[分析]

- 偏差と所要時間は、どちらも直後評価の方が小さい値になった
- ただし参加者は1名だけであり、繰り返しによる慣れとフィードバックの効果を分けることはできない
- 練習の条件が予定と合っていない部分があり、結果の解釈には注意が要る
- 次回以降、視覚群と追加フィードバックなし群も含めて人数を増やし、群間で比べられる形にする
