// ゼミ進捗報告スライド（2026-12-14）
// 写真のみ（表紙＋写真2枚）
#set page(width: 297mm, height: 167.6mm, margin: (x: 18mm, top: 13mm, bottom: 9mm), fill: white)
#set text(font: "Noto Sans CJK JP", size: 12.5pt, fill: black, lang: "ja")

// ---------- 1. 表紙 ----------
#v(30mm)
#text(size: 24pt, weight: "bold")[リアルタイム聴覚フィードバックを用いた\ 車いす推進技能学習の効果検証]
#v(9mm)
#line(length: 100%, stroke: 0.7pt + black)
#v(9mm)
#text(size: 14pt)[
  上山 颯太\
  ゼミ進捗報告　2026年12月14日
]
#pagebreak()

// ---------- 2-3. 写真（余白なし、めいっぱい） ----------
#set page(margin: 0mm)
#image("lab-room.jpg", width: 100%, height: 100%, fit: "contain")
#pagebreak()
#image("floor-tile.jpg", width: 100%, height: 100%, fit: "contain")
#pagebreak()
#image("course-space.svg", width: 100%, height: 100%, fit: "contain")
