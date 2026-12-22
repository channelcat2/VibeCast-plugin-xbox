// The picture of the tile on VibeCast's home page. Drawn with tools/tiles/tiles.py of VibeCast: tiles.py art/tile.js tile

SCENES.xbox = () => { // Somebody at the edge of a new world, under a green moon.
  const d = dice(14);
  let stars = ""; for (let i = 0; i < 46; i++) stars += `<circle cx="${d(R, 40)}" cy="${d(120, T)}" r="${d(1.3, .4)}" fill="#eaffdf" opacity="${d(.9, .25)}"/>`;
  let sparks = ""; for (let i = 0; i < 20; i++) sparks += `<circle cx="${d(R, 150)}" cy="${d(200, 70)}" r="${d(2, .7)}" fill="#d9ff9e" opacity="${d(.9, .3)}"/>`;
  const tower = (x, y, w, h, c) => `<path d="M${x - w / 2} 240V${y + w * .8}L${x} ${y}L${x + w / 2} ${y + w * .8}V240Z" fill="${c}"/><rect x="${x - 1}" y="${y + w}" width="2" height="${h}" rx="1" fill="#e9ffb0" opacity=".9"/>`;
  return {
    back: all(lin(["#2e9e2e", "#0f5a26", "#04200f"], 1, 0, .1, 1)) + stars + glow(262, 84, 170, "#c6ff8a", .7)
      + `<path d="M170 84A92 17 0 0 1 354 84" transform="rotate(-18 262 84)" fill="none" stroke="#e8ffc4" stroke-width="3" opacity=".5"/><circle cx="262" cy="84" r="54" fill="${lin(["#f6ffd9", "#9be36a", "#2f9a4a"], 0, 0, 1, 1)}"/><g fill="#1f7a3c" opacity=".28"><circle cx="244" cy="70" r="11"/><circle cx="281" cy="98" r="15"/><circle cx="272" cy="58" r="6"/><circle cx="244" cy="108" r="7"/></g>`
      + `<path d="M170 84A92 17 0 0 0 354 84" transform="rotate(-18 262 84)" fill="none" stroke="#f1ffd6" stroke-width="3" opacity=".8"/>`
      + tower(196, 128, 13, 26, "#0d5130") + tower(214, 108, 17, 34, "#0b472a") + tower(330, 118, 16, 30, "#0d5130")
      + `<path d="${hills([190, 178, 188, 174, 184, 172, 186])}" fill="#0a4025"/>`,
    front: `<path d="${hills([224, 220, 222, 214, 206, 210, 220])}" fill="#052313"/><path d="M226 240L236 196 262 178 300 176 322 190 346 184 380 200V240Z" fill="#03170c"/><path d="M236 196L262 178 300 176 322 190 346 184" fill="none" stroke="#a9f07a" stroke-opacity=".55" stroke-width="1.400"/>`
      + `<path d="M279 140C290 146 300 160 306 173 296 171 288 174 281 172Z" fill="#8de35a"/><path d="M272 144Q279 137 286 144L288 162 284 178H280.500L279 165 277.500 178H274L270 162Z" fill="#04140b"/><circle cx="279" cy="133" r="6.500" fill="#04140b"/><path d="M274 128.500A6.500 6.500 0 0 1 285 130" fill="none" stroke="#d9ffb0" stroke-width="1.300"/><path d="M271 146L262 158" stroke="#04140b" stroke-width="4" stroke-linecap="round"/><path d="M262 160L255 128" stroke="#f3ffd0" stroke-width="2.200" stroke-linecap="round"/><circle cx="255" cy="127" r="13" fill="${rad([[0, "#f4ffc0", .95], [.3, "#c8ff7a", .5], [1, "#9cff5a", 0]])}"/>` + sparks,
  };
};
