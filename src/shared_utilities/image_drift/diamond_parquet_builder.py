"""Native Vector SVG Generator for the Parquet.SourceGenerator Minimalist Diamond Parquet Mark.

Synthesizes the resolution-independent vector logo and avatar assets for Parquet.SourceGenerator
combining an interlocking diamond-oriented parquet tile field with a git-style commit branching
lineage and neon cyan/violet glowing nodes. Conforms to the BuilderModule protocol expected
by the image-reconcile CLI harness.
"""

# ruff: noqa: E501
from __future__ import annotations

from pathlib import Path

from PIL import Image

from shared_utilities.image_drift.imaging import render_svg
from shared_utilities.image_drift.svg_builder import FeatureRegion

FEATURE_REGIONS: list[FeatureRegion] = [
    FeatureRegion(key="diamond_tile", label="Diamond Tile", x0=65, y0=65, x1=445, y1=445),
    FeatureRegion(key="root_node", label="Root Node", x0=225, y0=325, x1=285, y1=385),
    FeatureRegion(key="center_trunk", label="Center Trunk", x0=225, y0=150, x1=285, y1=325),
    FeatureRegion(key="left_branch", label="Left Branch", x0=140, y0=175, x1=225, y1=275),
    FeatureRegion(key="right_branch", label="Right Branch", x0=285, y0=175, x1=370, y1=275),
]

VARIANTS: dict[str, dict[str, object]] = {
    "master": {
        "name": "Minimalist Diamond Parquet Master",
        "description": (
            "Resolution-independent vector mark for Parquet.SourceGenerator featuring an "
            "interlocking 45-degree diamond parquet tile card on dark navy-charcoal with a "
            "centered 3-way git fork graph carved into wood seams with glowing nodes."
        ),
    },
    "favicon": {
        "name": "Favicon Cut",
        "description": "High-contrast diamond parquet cut optimized for 16-32px display.",
    },
}

DEFAULT_VARIANT = "master"

_MASTER_SVG_TEMPLATE = """<svg version="1.1" xmlns="http://www.w3.org/2000/svg" width="1024" height="1024" viewBox="0 0 1024 1024" role="img" aria-label="Parquet.SourceGenerator Logo">
<title>Parquet.SourceGenerator Logo</title>
<desc>Minimalist Diamond Parquet Fork</desc>
<path d="M 0,0 L 1024,0 L 1024,1024 L 0,1024 Z" fill="#161D2C" transform="translate(0,0)"/>
<path d="M 0,0 L 67,67 L 67,310 L 19,341 L 19,343 L 43,328 L 93,375 L 40,375 L 36,373 L 37,375 L 20,376 L 19,378 L 113,377 L 113,375 L 96,375 L 47,327 L 48,324 L 96,293 L 96,291 L 90,292 L 69,306 L 69,70 L 102,102 L 103,271 L 105,272 L 104,106 L 139,139 L 139,256 L 142,256 L 142,144 L 146,146 L 209,209 L 209,212 L 214,213 L 213,216 L 372,374 L 373,379 L 302,446 L 242,510 L 203,548 L 199,548 L 189,555 L 176,571 L 170,574 L 169,578 L 145,599 L 131,616 L 130,620 L 69,680 L 69,456 L 67,456 L 67,683 L 12,737 L 3,749 L 0,749 L -1,642 L -3,643 L -4,666 L -5,741 L -19,728 L -19,705 L -20,726 L -30,718 L -30,708 L -32,708 L -32,714 L -44,703 L -44,680 L -45,701 L -69,680 L -70,457 L -73,674 L -113,633 L -114,549 L -112,547 L -112,499 L -111,493 L -109,493 L -111,480 L -122,484 L -124,495 L -125,572 L -122,573 L -126,599 L -124,600 L -126,620 L -128,622 L -128,485 L -73,456 L -77,455 L -129,482 L -134,481 L -131,484 L -133,613 L -137,610 L -138,574 L -139,607 L -152,595 L -153,525 L -153,593 L -161,586 L -161,516 L -165,520 L -166,580 L -191,556 L -191,545 L -196,549 L -199,549 L -199,546 L -202,547 L -202,574 L -206,572 L -375,401 L -375,375 L -145,143 L -143,143 L -142,254 L -141,142 L -73,184 L -74,373 L -72,375 L -92,375 L -92,357 L -95,357 L -97,375 L -117,376 L -115,379 L -22,379 L -22,377 L -69,377 L -69,187 L -47,199 L -47,196 L -66,184 L -64,180 L -5,120 L -3,120 L -4,161 L 0,162 Z" fill="#174068" transform="translate(513,134)"/>
<path d="M 0,0 L 164,165 L 165,170 L 94,237 L 34,301 L -5,339 L -9,339 L -19,346 L -32,362 L -38,365 L -39,369 L -63,390 L -77,407 L -78,411 L -139,471 L -138,243 L -88,216 L -64,192 L -57,176 L -56,179 L -63,193 L -79,211 L -135,244 L -82,271 L -78,270 L -4,195 L 22,172 L 22,170 L -53,170 L -53,164 L -52,167 L 21,165 L -31,113 L -38,118 L -37,113 L -33,110 L -28,111 L -22,117 L -22,120 L 25,165 L 89,165 L -36,39 L -52,50 L -51,45 L -44,38 L 0,2 Z" fill="#3A170B" transform="translate(721,343)"/>
<path d="M 0,0 L 3,7 L 5,7 L 44,57 L 33,46 L 29,48 L -80,158 L -18,158 L 41,99 L 42,104 L -13,159 L 64,159 L 63,161 L 60,161 L 60,163 L -13,164 L 13,187 L 90,266 L 85,265 L 88,268 L 86,397 L 82,394 L 81,358 L 80,391 L 67,379 L 66,309 L 66,377 L 58,370 L 58,300 L 54,304 L 53,364 L 28,340 L 28,329 L 23,333 L 20,333 L 20,330 L 17,331 L 17,358 L 13,356 L -156,185 L -156,159 L -2,4 Z" fill="#3B1E18" transform="translate(294,350)"/>
<path d="M 0,0 L 11,0 L 23,5 L 30,12 L 35,22 L 35,36 L 29,48 L 21,55 L 12,58 L 12,299 L 36,272 L 111,229 L 125,218 L 131,210 L 140,187 L 140,148 L 131,146 L 118,131 L 117,112 L 123,100 L 134,92 L 151,90 L 161,94 L 170,102 L 175,114 L 175,125 L 170,137 L 161,145 L 151,148 L 151,186 L 147,201 L 137,220 L 118,237 L 52,274 L 38,284 L 28,294 L 20,307 L 12,333 L 11,389 L 17,389 L 27,396 L 33,405 L 35,425 L 25,441 L 15,446 L 2,447 L -7,444 L -16,438 L -22,429 L -23,423 L -23,410 L -18,400 L -11,393 L 0,388 L 0,331 L -8,307 L -22,287 L -36,276 L -106,237 L -123,222 L -136,197 L -138,186 L -138,148 L -145,147 L -153,141 L -162,128 L -162,112 L -154,98 L -138,90 L -127,90 L -115,96 L -104,112 L -104,123 L -107,133 L -113,141 L -119,146 L -128,148 L -127,188 L -121,205 L -107,223 L -38,263 L -18,277 L -9,286 L 0,300 L 1,58 L -14,51 L -23,36 L -23,22 L -18,12 L -11,5 L -3,1 Z" fill="#8FFEFE" transform="translate(506,313)"/>
<path d="M 0,0 L 134,0 L 238,104 L 210,129 L 206,127 L 127,54 L 103,29 L 79,7 L 75,6 L 205,133 L 168,165 L 60,56 L 7,5 L 0,2 Z" fill="#C38151" transform="translate(142,513)"/>
<path d="M 0,0 L 67,67 L 67,310 L 21,341 L 18,341 L 18,246 L 28,239 L 38,224 L 40,219 L 40,199 L 36,188 L 22,173 L 0,166 Z" fill="#E1AC76" transform="translate(513,134)"/>
<path d="M 0,0 L 2,0 L 2,227 L -53,281 L -62,293 L -65,293 L -65,184 L -50,180 L -41,175 L -34,169 L -25,150 L -25,131 L -29,120 L -36,111 L -47,103 L -47,56 L -37,30 L -28,19 L -15,9 Z" fill="#A86D4B" transform="translate(578,590)"/>
<path d="M 0,0 L 0,115 L -65,180 L -70,179 L -135,139 L -27,27 Z" fill="#E6B17D" transform="translate(509,134)"/>
<path d="M 0,0 L 28,17 L 36,25 L 44,39 L 49,57 L 49,103 L 38,111 L 28,127 L 27,150 L 31,161 L 37,169 L 46,177 L 65,183 L 66,187 L 64,285 L 50,272 L 50,249 L 49,270 L 39,262 L 39,252 L 37,252 L 37,258 L 25,247 L 25,224 L 24,245 L 0,224 Z" fill="#B57D60" transform="translate(444,590)"/>
<path d="M 0,0 L 5,1 L 4,3 L -50,31 L -50,166 L -49,132 L -46,124 L -49,108 L -48,41 L -45,30 L -33,25 L -34,93 L -36,95 L -35,179 L -32,183 L -30,182 L -30,187 L -17,199 L -13,200 L -11,205 L 3,219 L 6,2 L 8,3 L 8,226 L 32,247 L 32,226 L 34,225 L 35,252 L 44,259 L 45,254 L 47,254 L 47,264 L 57,272 L 57,251 L 59,249 L 59,274 L 72,287 L 72,212 L 73,189 L 75,186 L 75,323 L 16,266 L -122,125 L -123,93 L -119,95 L -117,91 L -114,91 L -113,102 L -90,125 L -89,66 L -83,61 L -83,132 L -76,139 L -76,56 L -74,141 L -63,152 L -61,115 L -59,156 L -57,158 L -55,34 L -58,33 L -55,30 L -57,27 L -52,27 L -5,2 Z" fill="#381C18" transform="translate(436,588)"/>
<path d="M 0,0 L 68,42 L 67,231 L 69,231 L 69,233 L 49,233 L 49,215 L 46,215 L 44,233 L 24,234 L 20,223 L 20,194 L 36,180 L 42,165 L 42,149 L 36,128 L 28,120 L 11,112 L 0,111 Z" fill="#BD8360" transform="translate(372,276)"/>
<path d="M 0,0 L 12,8 L 162,161 L 95,161 L 95,158 L 71,138 L -35,32 L -34,29 L -1,1 Z" fill="#B47145" transform="translate(722,348)"/>
<path d="M 0,0 L 56,28 L 57,31 L 56,164 L 35,184 L 35,157 L 33,157 L 33,185 L 31,190 L 11,210 L 9,210 L 8,173 L 8,211 L 5,212 L 5,216 L 0,222 Z" fill="#AE6C42" transform="translate(582,590)"/>
<path d="M 0,0 L 68,0 L 66,3 L 57,6 L -101,165 L -135,137 L -133,133 Z" fill="#B47248" transform="translate(815,513)"/>
<path d="M 0,0 L 2,0 L 32,37 L -84,155 L -153,155 L -56,56 Z" fill="#DFA670" transform="translate(292,354)"/>
<path d="M 0,0 L 2,0 L 0,218 L -40,177 L -41,93 L -39,91 L -39,43 L -38,37 L -36,37 L -38,24 L -49,28 L -51,39 L -52,116 L -49,117 L -53,143 L -51,144 L -53,164 L -55,166 L -55,29 L -8,4 Z" fill="#7C4734" transform="translate(440,590)"/>
<path d="M 0,0 L 26,15 L 27,30 L 31,41 L 39,52 L 49,59 L 49,190 L 0,188 Z" fill="#E0A876" transform="translate(444,321)"/>
<path d="M 0,0 L 63,0 L 63,2 L -71,133 L -103,104 L -1,2 Z" fill="#7F4A36" transform="translate(747,513)"/>
<path d="M 0,0 L 11,0 L 23,5 L 30,12 L 35,22 L 35,36 L 29,48 L 21,55 L 12,58 L 12,299 L 36,272 L 111,229 L 125,218 L 131,210 L 140,187 L 140,148 L 131,146 L 118,131 L 117,112 L 123,100 L 134,92 L 151,90 L 161,94 L 170,102 L 175,114 L 175,125 L 170,137 L 161,145 L 151,148 L 151,186 L 147,201 L 137,220 L 118,237 L 101,247 L 101,244 L 127,227 L 142,204 L 144,204 L 147,188 L 148,146 L 168,136 L 172,112 L 169,112 L 165,131 L 157,139 L 149,142 L 138,141 L 138,145 L 144,146 L 144,188 L 137,208 L 113,232 L 31,279 L 8,310 L 9,53 L 3,53 L -7,48 L -15,37 L -16,24 L -6,8 L -17,16 L -20,24 L -20,34 L -14,46 L -7,52 L 4,56 L 4,268 L 2,305 L 0,304 L 1,58 L -14,51 L -23,36 L -23,22 L -18,12 L -11,5 L -3,1 Z" fill="#8DFEFE" transform="translate(506,313)"/>
<path d="M 0,0 L 33,32 L 33,202 L 24,220 L 0,236 Z" fill="#B87A53" transform="translate(582,204)"/>
<path d="M 0,0 L 75,0 L 75,2 L -26,102 L -83,75 L -37,48 L -24,38 L -10,21 L -3,7 Z" fill="#C3895C" transform="translate(668,513)"/>
<path d="M 0,0 L 77,0 L 84,17 L 101,39 L 158,73 L 158,75 L 105,102 L 90,90 L 58,58 L 47,44 L 0,1 Z" fill="#8E5745" transform="translate(280,513)"/>
<path d="M 0,0 L 127,128 L 62,128 L 6,71 L 9,61 L 9,42 L -2,22 L -14,13 L -9,8 Z" fill="#86523B" transform="translate(684,381)"/>
<path d="M 0,0 L 13,12 L 6,30 L 8,58 L -49,114 L -112,114 L -79,79 Z" fill="#B77852" transform="translate(325,395)"/>
<path d="M 0,0 L 4,1 L 6,5 L 48,36 L 62,49 L 70,49 L 68,44 L 70,43 L 82,55 L 94,62 L 140,108 L 155,118 L 166,129 L 131,162 L 127,160 L 30,61 L 33,60 L 34,63 L 43,66 L 74,88 L 74,90 L 78,91 L 80,96 L 92,104 L 91,101 L 94,101 L 80,89 L 80,86 L 86,88 L 81,83 L 88,86 L 83,78 L 52,55 L 50,51 L 55,54 L 54,48 L 9,15 L 6,11 L 7,8 L 0,2 Z" fill="#C07E4F" transform="translate(181,516)"/>
<path d="M 0,0 L 2,0 L 0,110 L -15,114 L -30,125 L -69,76 L -72,75 L -38,38 Z" fill="#ECBD89" transform="translate(368,277)"/>
<path d="M 0,0 L 11,0 L 23,6 L 34,22 L 34,33 L 31,43 L 19,56 L 10,58 L 11,98 L 23,125 L 44,142 L 100,173 L 120,187 L 129,196 L 136,212 L 136,217 L 134,217 L 132,211 L 130,211 L 120,197 L 113,195 L 102,186 L 32,147 L 15,132 L 2,107 L 0,96 L 0,58 L -7,57 L -15,51 L -24,38 L -24,22 L -20,13 L -7,2 Z" fill="#F0D7FE" transform="translate(368,403)"/>
<path d="M 0,0 L 2,0 L 3,37 L 7,35 L 11,48 L 13,45 L 13,49 L 17,49 L 21,55 L 34,62 L 49,65 L 47,164 L 33,151 L 33,128 L 32,149 L 22,141 L 22,131 L 20,131 L 20,137 L 8,126 L 8,103 L 7,124 L -10,109 L -5,48 L -3,49 L -2,58 L 0,58 Z" fill="#945536" transform="translate(461,711)"/>
<path d="M 0,0 L 5,2 L 68,58 L 67,63 L 60,67 L 47,83 L 41,86 L 40,90 L 18,109 L 0,130 Z" fill="#693A2B" transform="translate(642,622)"/>
<path d="M 0,0 L 34,32 L 34,145 L 18,149 L 0,160 Z" fill="#935F49" transform="translate(618,241)"/>
<path d="M 0,0 L 69,0 L 192,120 L 191,122 L 181,113 L 133,65 L 129,64 L 109,47 L 109,52 L 105,54 L 101,52 L 101,50 L 45,8 L 43,4 L 39,3 L 47,12 L 47,16 L 93,51 L 94,58 L 90,56 L 124,82 L 129,91 L 123,88 L 126,92 L 119,89 L 119,92 L 132,101 L 131,107 L 124,105 L 117,98 L 117,94 L 72,64 L 86,79 L 87,82 L 83,80 L 7,5 L 0,2 Z" fill="#D2945E" transform="translate(142,513)"/>
<path d="M 0,0 L 21,20 L 11,15 L 16,123 L 20,126 L 20,139 L 21,127 L 24,124 L 24,27 L 27,91 L 26,170 L 32,175 L 31,136 L 34,138 L 34,143 L 36,142 L 37,150 L 39,136 L 41,134 L 44,136 L 47,209 L 43,226 L 35,237 L 25,245 L 25,255 L 23,257 L 22,338 L 18,341 L 18,246 L 28,239 L 38,224 L 40,219 L 40,199 L 36,188 L 22,173 L 0,166 Z" fill="#E5B17C" transform="translate(513,134)"/>
<path d="M 0,0 L 68,0 L 66,3 L 57,6 L -101,165 L -113,156 L -112,152 L -93,135 L -91,130 L -77,117 L -75,112 L -64,104 L -26,58 L 38,2 L 0,1 Z" fill="#B37147" transform="translate(815,513)"/>
<path d="M 0,0 L 1,243 L -45,274 L -47,273 L -45,271 L -44,190 L -41,178 L -34,174 L -24,159 L -20,142 L -22,76 L -20,77 L -19,96 L -16,99 L -16,114 L -17,108 L -19,108 L -17,142 L -14,154 L -14,180 L -10,183 L -6,241 L -1,242 L -1,1 Z" fill="#CF9B6E" transform="translate(579,201)"/>
<path d="M 0,0 L 66,65 L 15,111 L 0,109 Z" fill="#915941" transform="translate(655,278)"/>
<path d="M 0,0 L 2,0 L 2,88 L 4,87 L 3,44 L 8,39 L 9,45 L 10,32 L 18,39 L 27,175 L -15,174 L -15,112 L -13,111 L -12,128 L -11,119 L -13,57 L -11,58 L -6,142 L -4,125 L 0,126 L 1,124 L -2,61 Z" fill="#D09568" transform="translate(461,334)"/>
<path d="M 0,0 L 2,29 L 8,26 L 9,33 L 9,69 L 17,67 L 17,89 L 18,78 L 20,80 L 22,104 L 21,169 L 23,171 L 3,171 L 3,153 L 0,153 L -2,171 L -22,172 L -26,161 L -26,134 L -18,131 L -10,123 L -1,104 L -3,8 Z" fill="#A36A55" transform="translate(418,338)"/>
<path d="M 0,0 L 12,8 L 151,150 L 147,152 L 139,141 L 108,119 L 102,110 L 90,102 L 90,98 L 79,91 L 74,82 L 68,78 L 68,75 L 28,42 L 23,41 L 21,37 L 11,32 L -7,11 L -22,23 L -21,27 L 5,53 L 36,76 L 39,83 L 43,81 L 65,103 L 75,108 L 75,111 L 77,111 L 77,121 L 81,123 L 81,125 L 76,123 L 74,119 L 69,117 L 63,110 L 64,107 L 62,105 L 53,105 L 47,99 L 47,96 L 39,92 L 39,90 L 5,63 L 31,88 L 32,92 L 23,89 L 17,82 L 12,80 L -35,32 L -34,29 L -1,1 Z" fill="#BA7A4D" transform="translate(722,348)"/>
<path d="M 0,0 L -1,126 L -5,123 L -6,87 L -7,120 L -20,108 L -21,38 L -21,106 L -29,99 L -29,29 L -33,33 L -34,93 L -59,69 L -59,58 L -67,62 L -67,59 L -12,10 Z" fill="#BA7748" transform="translate(381,621)"/>
<path d="M 0,0 L 1,214 L -54,268 L -63,280 L -66,280 L -66,277 L -64,277 L -63,173 L -38,165 L -38,184 L -42,206 L -37,216 L -39,226 L -37,226 L -35,231 L -37,246 L -33,243 L -29,211 L -27,211 L -27,216 L -24,218 L -24,226 L -26,226 L -28,231 L -25,229 L -23,233 L -18,228 L -18,184 L -16,184 L -15,203 L -12,202 L -12,24 L -10,20 L -8,30 L -10,100 L -6,112 L -9,218 L -2,211 L -3,179 L -5,180 L -4,154 L -1,154 L -1,24 Z" fill="#8C4F32" transform="translate(579,603)"/>
<path d="M 0,0 L 11,0 L 23,5 L 30,12 L 35,22 L 35,36 L 29,48 L 11,60 L 10,308 L 7,310 L 9,53 L 3,53 L -7,48 L -15,37 L -16,24 L -6,8 L -17,16 L -20,24 L -20,34 L -14,46 L -7,52 L 4,56 L 4,268 L 2,305 L 0,304 L 1,58 L -14,51 L -23,36 L -23,22 L -18,12 L -11,5 L -3,1 Z" fill="#99FDFE" transform="translate(506,313)"/>
<path d="M 0,0 L 56,28 L 57,31 L 56,164 L 50,168 L 48,78 L 47,96 L 45,97 L 44,94 L 42,96 L 40,37 L 39,66 L 37,67 L 36,64 L 32,69 L 32,129 L 27,128 L 22,56 L 22,13 L 4,4 L 3,217 L 0,222 Z" fill="#B7835E" transform="translate(582,590)"/>
<path d="M 0,0 L 96,0 L 94,5 L 83,16 L 0,63 Z" fill="#946655" transform="translate(531,513)"/>
<path d="M 0,0 L 2,2 L -59,38 L -69,48 L -77,61 L -83,77 L -85,87 L -86,143 L -80,143 L -70,150 L -62,165 L -62,179 L -72,195 L -85,201 L -95,201 L -104,198 L -113,192 L -119,183 L -120,164 L -115,154 L -108,147 L -97,142 L -96,95 L -95,142 L -97,144 L -93,145 L -93,98 L -90,137 L -88,81 L -81,60 L -71,46 L -56,31 L -10,5 Z" fill="#8CFEFE" transform="translate(603,559)"/>
<path d="M 0,0 L 2,0 L 5,19 L 10,29 L 24,42 L 23,65 L 19,82 L 2,82 L -47,34 L -46,31 L -6,4 Z" fill="#B77D57" transform="translate(607,427)"/>
<path d="M 0,0 L 2,1 L 3,24 L 5,19 L 6,70 L 8,68 L 9,82 L 8,59 L 11,60 L 11,84 L 8,86 L 10,92 L 8,93 L 7,106 L 1,108 L 1,166 L -1,166 L -2,177 L -3,157 L -8,216 L -16,211 L -16,94 L -14,98 L -13,25 L -10,39 L -9,34 L -6,35 L -5,12 L -4,50 L -1,46 L 0,23 Z" fill="#B6774E" transform="translate(460,603)"/>
<path d="M 0,0 L 3,0 L 3,162 L -1,161 L 0,120 L -62,182 L -62,184 L -43,196 L -44,200 L -66,187 L -66,377 L -19,377 L -19,379 L -112,379 L -113,381 L -114,376 L -112,375 L -94,374 L -92,357 L -89,357 L -89,375 L -69,375 L -71,373 L -71,184 L -138,142 L -138,254 L -140,255 L -141,142 L -136,137 L -136,139 L -69,179 L -65,178 L -2,115 L -1,4 Z" fill="#49210E" transform="translate(510,134)"/>
<path d="M 0,0 L 91,0 L 90,57 L 17,16 L 0,2 Z" fill="#C18A68" transform="translate(400,513)"/>
<path d="M 0,0 L 10,9 L 1,38 L -24,57 L -33,68 L -33,65 L -37,64 L -26,50 L -21,47 L -19,48 L -14,39 L -35,59 L -37,58 L -8,27 L -61,76 L -63,82 L -96,114 L -112,114 L -79,79 Z" fill="#BF8159" transform="translate(325,395)"/>
<path d="M 0,0 L 19,17 L 21,56 L -55,56 L -49,49 Z" fill="#AE7257" transform="translate(335,454)"/>
<path d="M 0,0 L 55,54 L -19,55 L -17,15 L -7,8 Z" fill="#B87E55" transform="translate(688,455)"/>
<path d="M 0,0 L 7,0 L 35,18 L 35,142 L 33,146 L 32,118 L 31,128 L 28,121 L 29,106 L 26,110 L 24,107 L 21,107 L 20,66 L 15,67 L 13,42 L 10,57 L 4,45 L 3,35 L 6,27 L 4,26 L 4,14 L 0,17 Z" fill="#B87F5E" transform="translate(405,300)"/>
<path d="M 0,0 L 50,47 L -3,47 L -7,45 L -6,47 L -25,49 L -25,16 Z" fill="#B97D55" transform="translate(556,462)"/>
<path d="M 0,0 L -1,21 L -72,89 L -74,87 L -117,134 L -129,142 L -135,139 L -133,135 L -27,27 Z" fill="#E8B682" transform="translate(509,134)"/>
<path d="M 0,0 L 1,19 L -12,30 L -21,42 L -26,42 L -60,76 L -93,112 L -95,119 L -113,136 L -127,128 L -99,102 L -73,72 L -53,56 L 0,6 Z" fill="#DDA675" transform="translate(508,149)"/>
<path d="M 0,0 L 61,0 L 140,79 L 138,80 L 96,40 L 87,34 L 96,42 L 96,46 L 91,44 L 93,48 L 87,44 L 100,62 L 92,58 L 88,53 L 84,54 L 80,51 L 79,47 L 70,40 L 70,37 L 53,24 L 42,18 L 42,20 L 38,19 L 38,17 L 24,7 L 25,11 L 20,10 L 14,4 L 3,3 Z" fill="#CD8E5B" transform="translate(215,513)"/>
<path d="M 0,0 L 2,0 L 1,41 L 3,41 L 3,46 L -13,50 L -22,56 L -28,61 L -37,78 L -61,64 L -5,6 Z" fill="#AF7F64" transform="translate(508,254)"/>
<path d="M 0,0 L 4,64 L 3,143 L 9,148 L 8,109 L 11,111 L 11,116 L 13,115 L 14,123 L 16,109 L 18,107 L 21,109 L 24,182 L 20,199 L 12,210 L 2,218 L 2,228 L 0,230 L -1,311 L -5,314 L -5,219 L 5,212 L 15,197 L 17,192 L 17,172 L 13,161 L 7,153 L -1,146 L -23,139 L -23,136 L -13,136 L 0,141 L 0,25 Z" fill="#E1AF7A" transform="translate(536,161)"/>
<path d="M 0,0 L 3,67 L 3,86 L 0,91 L -4,94 L -23,71 L -21,21 L -1,1 Z" fill="#EAB988" transform="translate(342,308)"/>
<path d="M 0,0 L 15,0 L -30,42 L -58,73 L -7,31 L -4,25 L 4,19 L 5,15 L 16,8 L 23,0 L 26,1 L -54,77 L -60,85 L -68,92 L -87,83 L -64,61 L -62,63 L -66,67 L -57,61 L -55,56 L -42,43 L -44,42 L -12,11 Z" fill="#BB7E53" transform="translate(695,516)"/>
<path d="M 0,0 L 11,0 L 23,6 L 34,22 L 34,33 L 31,43 L 19,56 L 10,58 L 11,98 L 23,125 L 44,142 L 111,180 L 129,196 L 127,199 L 110,184 L 97,176 L 97,174 L 37,142 L 15,120 L 7,98 L 6,55 L 15,53 L 23,47 L 30,36 L 30,19 L 28,19 L 20,7 L 13,5 L 13,3 L -4,5 L -12,9 L -18,16 L -21,25 L -21,34 L -17,43 L -10,51 L 3,56 L 4,99 L 10,116 L 16,126 L 35,145 L 104,183 L 119,195 L 118,197 L 112,194 L 102,186 L 32,147 L 15,132 L 2,107 L 0,96 L 0,58 L -7,57 L -15,51 L -24,38 L -24,22 L -20,13 L -7,2 Z" fill="#B68EF2" transform="translate(368,403)"/>
<path d="M 0,0 L 64,1 L 4,2 L -62,69 L -23,32 L -23,29 L -17,25 L -15,26 L -17,32 L -45,59 L -60,77 L -18,34 L 9,15 L 7,19 L -54,77 L -79,107 L -102,129 L -104,128 L -93,113 L -66,88 L -62,80 L -66,84 L -70,83 L -76,89 L -78,88 L -67,75 L -108,111 L -129,134 L -133,135 L -131,131 Z M -16,23 L -15,25 L -17,24 Z" fill="#B8754A" transform="translate(814,514)"/>
<path d="M 0,0 L 9,7 L 15,24 L 18,24 L 15,46 L 19,84 L 16,92 L 17,109 L 15,111 L 0,109 Z" fill="#A96E4F" transform="translate(655,278)"/>
<path d="M 0,0 L 34,27 L 34,29 L 42,33 L 42,36 L 49,42 L 57,42 L 64,54 L 104,83 L 114,92 L 113,96 L 128,96 L 128,93 L 133,96 L 155,97 L 156,95 L 157,98 L 90,98 L 90,95 L 66,75 L 20,28 L 20,26 L 26,28 L 18,16 L 0,2 Z" fill="#A7643E" transform="translate(727,411)"/>
<path d="M 0,0 L 5,3 L 5,7 L 9,8 L 14,23 L 15,74 L 4,82 L -6,98 L -7,121 L -3,132 L 3,140 L 12,148 L 31,154 L 32,157 L 23,157 L 4,147 L 0,141 L -4,141 L -10,126 L -11,104 L -4,73 L -3,14 Z" fill="#AB795F" transform="translate(478,619)"/>
<path d="M 0,0 L 3,1 L 4,16 L 8,27 L 16,38 L 26,45 L 26,176 L 20,173 L 11,38 L 8,38 L 5,33 L 0,18 L -1,1 Z" fill="#C5A17F" transform="translate(467,335)"/>
<path d="M 0,0 L 5,4 L 3,8 L -55,69 L -143,150 L -149,155 L -153,154 L -56,56 Z" fill="#DDA56F" transform="translate(292,354)"/>
<path d="M 0,0 L 2,1 L 3,10 L -1,13 L 0,9 L -7,17 L -10,17 L -7,20 L -8,22 L 3,11 L 6,12 L 7,18 L -48,74 L -69,74 L -59,66 L -30,30 L -30,27 L -13,11 Z" fill="#C0825E" transform="translate(324,435)"/>
<path d="M 0,0 L 1,19 L -18,35 L -86,102 L -96,98 L -93,93 L -86,87 L -86,89 L -84,88 L -83,85 L -65,71 L -63,65 L -5,6 Z" fill="#E9B580" transform="translate(508,198)"/>
<path d="M 0,0 L 2,0 L 2,8 L -4,17 L -33,43 L -35,48 L -104,121 L -111,118 L -110,114 L -34,31 L -25,22 L -20,22 L -16,19 L -1,2 Z" fill="#E8B480" transform="translate(507,168)"/>
<path d="M 0,0 L 16,7 L 15,141 L 9,145 L 7,55 L 6,73 L 4,74 L 3,71 L 1,73 L 0,51 Z" fill="#BB7C4E" transform="translate(623,613)"/>
<path d="M 0,0 L 14,9 L 14,11 L 63,50 L 77,57 L 103,78 L 109,85 L 102,82 L 102,85 L 115,94 L 116,97 L 114,100 L 107,98 L 100,91 L 100,87 L 55,57 L 69,72 L 70,75 L 66,73 L 2,10 L 0,4 L -2,4 L 0,2 Z" fill="#CC8D59" transform="translate(159,520)"/>
<path d="M 0,0 L 1,214 L -54,268 L -63,280 L -66,280 L -66,277 L -33,243 L -29,211 L -27,211 L -27,216 L -24,218 L -24,226 L -26,226 L -28,231 L -25,229 L -23,233 L -18,228 L -18,184 L -16,184 L -15,203 L -12,202 L -12,24 L -10,20 L -8,30 L -10,100 L -6,112 L -9,218 L -2,211 L -3,179 L -5,180 L -4,154 L -1,154 L -1,24 Z" fill="#55281D" transform="translate(579,603)"/>
<path d="M 0,0 L 13,13 L 10,13 L 7,33 L 10,34 L 8,34 L 9,54 L 7,61 L 9,62 L 5,132 L 7,133 L 7,157 L 6,164 L 4,165 L 3,235 L 0,236 Z" fill="#C69069" transform="translate(582,204)"/>
<path d="M 0,0 L 7,8 L -86,101 L -89,98 L -84,89 L -98,102 L -94,99 L -92,100 L -101,109 L -106,109 L -102,100 L -51,53 L -32,32 Z" fill="#DEA36F" transform="translate(317,384)"/>
<path d="M 0,0 L 2,0 L 1,78 L 6,175 L -15,174 L -15,112 L -13,111 L -12,128 L -11,119 L -13,57 L -11,58 L -6,142 L -4,125 L 0,126 L 1,124 L -2,61 Z" fill="#CE9061" transform="translate(461,334)"/>
<path d="M 0,0 L 15,0 L 13,4 L -11,26 L -74,74 L -90,90 L -87,89 L -87,92 L -103,108 L -110,103 L -109,101 L -105,100 L -26,20 L -2,1 Z" fill="#7B4A37" transform="translate(754,516)"/>
<path d="M 0,0 L 2,1 L 2,237 L 25,221 L 29,222 L 29,224 L -19,256 L 29,305 L 46,306 L 47,310 L -49,310 L -47,306 L -31,305 L -33,302 L -27,305 L 25,306 L -22,260 L -48,274 L -48,272 L 0,241 Z" fill="#451B05" transform="translate(580,203)"/>
<path d="M 0,0 L 11,0 L 17,3 L 24,11 L 25,26 L 14,38 L 1,39 L -7,35 L -13,27 L -14,15 L -10,7 L -4,2 Z" fill="#075A71" transform="translate(646,413)"/>
<path d="M 0,0 L 11,0 L 23,8 L 25,12 L 25,26 L 20,34 L 12,39 L 1,39 L -7,35 L -13,25 L -13,13 L -8,5 Z" fill="#065C72" transform="translate(506,711)"/>
<path d="M 0,0 L 15,2 L 22,8 L 25,14 L 25,25 L 20,33 L 13,38 L 0,39 L -8,34 L -13,27 L -14,15 L -9,6 Z" fill="#402D87" transform="translate(367,413)"/>
<path d="M 0,0 L 0,3 L -10,13 L -10,15 L -3,9 L -3,11 L 0,11 L 4,7 L 0,16 L -27,40 L -28,44 L -36,52 L -36,55 L -25,44 L -23,46 L -34,58 L -52,74 L -68,63 L -67,61 L -64,61 L -27,23 L -10,7 L -5,5 Z" fill="#AA673F" transform="translate(748,587)"/>
<path d="M 0,0 L 11,0 L 19,4 L 24,10 L 25,25 L 15,37 L 1,39 L -12,28 L -13,14 L -9,6 Z" fill="#18637E" transform="translate(506,323)"/>
<path d="M 0,0 L 11,6 L 11,10 L 13,10 L 14,62 L 13,109 L 11,109 L 10,124 L 8,125 L 8,111 L 5,111 L 4,108 L 0,20 Z" fill="#E2AD78" transform="translate(524,149)"/>
<path d="M -3,1 L 0,1 L -8,13 L -9,26 L -1,41 L 15,46 L 14,231 L 11,289 L 10,49 L 1,47 L -11,36 L -15,27 L -15,17 L -11,8 Z" fill="#A3FEFE" transform="translate(500,320)"/>
<path d="M 0,0 L 2,4 L 2,142 L 1,130 L -2,130 L -2,154 L 0,155 L 1,187 L -7,194 L -8,182 L -1,28 Z" fill="#A05F3C" transform="translate(577,627)"/>
<path d="M 0,0 L 1,71 L 5,65 L 14,61 L 3,89 L 1,153 L -2,144 L -2,115 L -3,153 L -8,153 L -6,150 L -6,103 L -8,88 L -14,70 L -29,49 L -25,48 L -16,58 L -11,69 L -9,69 L -17,52 L -16,49 L -11,55 L -6,66 L -5,31 L -3,30 L -2,36 L -1,34 Z" fill="#8DF5FC" transform="translate(513,551)"/>
<path d="M 0,0 L 11,0 L 23,5 L 30,12 L 35,22 L 35,36 L 29,48 L 18,56 L 20,51 L 25,49 L 31,37 L 31,20 L 25,11 L 14,4 L 0,4 L -11,9 L -17,16 L -20,24 L -20,34 L -14,46 L -7,52 L 4,56 L 4,268 L 2,305 L 0,304 L 1,58 L -14,51 L -23,36 L -23,22 L -18,12 L -11,5 L -3,1 Z" fill="#58E7F0" transform="translate(506,313)"/>
<path d="M 0,0 L 5,0 L 8,3 L 8,0 L 12,2 L 31,17 L 13,1 L 27,0 L 30,2 L 46,20 L 91,61 L 88,61 L 68,44 L 68,49 L 64,51 L 4,5 L 2,1 Z" fill="#CF905B" transform="translate(183,516)"/>
<path d="M 0,0 L 1,131 L -67,63 L -67,60 L -59,56 L -58,67 L -35,90 L -34,31 L -28,26 L -28,97 L -21,104 L -21,21 L -19,106 L -8,117 L -6,80 L -4,121 L -2,123 L -1,2 Z" fill="#7F4526" transform="translate(381,623)"/>
<path d="M 0,0 L 2,1 L 1,20 L -6,64 L -8,98 L -15,104 L -15,4 L -4,2 Z" fill="#9F5F3C" transform="translate(531,772)"/>
<path d="M 0,0 L 1,3 L -34,40 L -83,84 L -102,104 L -103,109 L -100,110 L -92,102 L -96,105 L -98,104 L -83,90 L -81,91 L -87,97 L -86,104 L -108,126 L -124,126 L -121,122 L -122,117 L -126,118 L -107,96 L -103,93 L -102,95 L -92,84 L -92,87 L -88,85 L -68,69 L -58,56 L -1,2 Z" fill="#D79A66" transform="translate(316,382)"/>
<path d="M 0,0 L 10,9 L 1,38 L -24,57 L -33,68 L -33,65 L -37,64 L -35,60 L -26,50 L -21,47 L -19,48 L -14,39 L -35,59 L -37,58 L -8,27 L -25,41 L -28,41 L -28,39 L -8,22 L 4,7 L -6,16 L -10,16 L -60,64 L -63,66 L -62,62 Z" fill="#C38664" transform="translate(325,395)"/>
<path d="M 0,0 L 10,10 L 10,13 L -14,37 L -23,51 L -50,51 L -8,7 Z" fill="#A96E54" transform="translate(335,458)"/>
<path d="M 0,0 L 7,2 L 7,0 L 47,0 L 50,3 L 49,6 L 53,14 L 55,14 L 55,16 L 49,18 L 49,23 L 64,38 L 56,39 L 45,33 L 0,1 Z" fill="#C48865" transform="translate(408,516)"/>
<path d="M 0,0 L 1,3 L -6,17 L -22,35 L -78,68 L -22,96 L -24,103 L -24,238 L -82,295 L -75,281 L -75,243 L -73,244 L -73,281 L -51,260 L -49,228 L -47,228 L -47,255 L -27,235 L -26,100 L -82,71 L -80,70 L -81,67 L -31,40 L -7,16 L -5,10 Z" fill="#6A3823" transform="translate(664,519)"/>
<path d="M 0,0 L 28,17 L 42,35 L 41,37 L 39,36 L 38,32 L 17,14 L 16,59 L 11,64 L 10,48 L 5,53 L 4,43 L 3,111 L 1,113 L 0,107 Z" fill="#C3835B" transform="translate(444,590)"/>
<path d="M 0,0 L 5,0 L -1,7 L -61,64 L -121,128 L -160,166 L -165,164 L -197,135 L -196,133 L -164,161 L -160,159 L -4,3 Z" fill="#592B1A" transform="translate(876,516)"/>
<path d="M 0,0 L 2,2 L -59,38 L -69,48 L -77,61 L -83,77 L -85,87 L -86,143 L -80,143 L -70,150 L -62,165 L -62,179 L -72,195 L -85,201 L -95,201 L -104,198 L -113,192 L -119,183 L -120,164 L -115,154 L -108,147 L -97,142 L -95,95 L -95,142 L -115,159 L -117,176 L -112,188 L -98,197 L -84,197 L -70,189 L -65,178 L -65,165 L -76,148 L -89,145 L -88,81 L -81,60 L -71,46 L -56,31 L -10,5 Z" fill="#3EE3E9" transform="translate(603,559)"/>
<path d="M 0,0 L 2,239 L 26,212 L 101,169 L 115,158 L 121,150 L 130,127 L 130,88 L 121,86 L 111,76 L 107,67 L 107,52 L 109,53 L 111,67 L 115,75 L 119,80 L 134,86 L 134,128 L 127,148 L 103,172 L 21,219 L 3,244 L 0,245 Z" fill="#49E9EF" transform="translate(516,373)"/>
<path d="M 0,0 L 34,33 L 34,35 L 4,59 L 4,52 L 2,52 L 0,2 Z" fill="#985E43" transform="translate(687,310)"/>
<path d="M 0,0 L 7,5 L 13,117 L 13,140 L 7,140 L 6,101 L 0,33 Z" fill="#D29B70" transform="translate(472,368)"/>
<path d="M 0,0 L 2,0 L 2,59 L -23,35 L -23,24 L -25,23 L -1,3 Z" fill="#BB7747" transform="translate(345,655)"/>
<path d="M 0,0 L 2,1 L -10,14 L -7,15 L -3,12 L -3,15 L -75,87 L -83,81 L -82,78 L -22,23 L -4,3 Z" fill="#A86842" transform="translate(789,591)"/>
<path d="M 0,0 L 2,0 L 1,20 L -12,29 L -13,32 L -16,32 L -51,66 L -56,67 L -61,64 L -5,6 Z" fill="#BB8463" transform="translate(508,254)"/>
<path d="M 0,0 L 3,7 L 5,7 L 44,57 L 33,46 L 29,48 L -85,161 L -156,161 L -156,159 L -86,159 L 29,42 L 0,6 L -1,2 Z" fill="#622F1B" transform="translate(294,350)"/>
<path d="M 0,0 L 2,2 L -17,13 L -5,27 L 19,47 L -3,47 L -7,45 L -6,47 L -25,49 L -25,16 Z" fill="#BD8864" transform="translate(556,462)"/>
<path d="M 0,0 L 28,23 L 30,27 L 116,104 L 120,111 L 135,124 L 143,120 L 143,118 L 166,100 L 164,107 L 142,123 L 101,160 L 97,161 L 131,129 L 0,1 Z" fill="#622F15" transform="translate(215,517)"/>
<path d="M 0,0 L 2,0 L 0,4 L -26,31 L -6,12 L -4,12 L -9,21 L -16,23 L -20,27 L -26,35 L -25,39 L -44,55 L -52,69 L -72,87 L -86,87 L -84,84 L -20,20 L -19,16 L -1,1 Z" fill="#B67753" transform="translate(315,422)"/>
<path d="M 0,0 L 11,4 L 10,115 L 5,114 L 0,42 Z" fill="#BE7D4D" transform="translate(604,604)"/>
<path d="M -3,1 L -1,3 L -11,18 L -22,30 L -25,30 L -25,33 L -29,34 L -29,37 L -39,45 L -41,43 L -47,49 L -47,53 L -61,65 L -74,81 L -84,76 L -56,51 L -30,21 L -19,12 L -16,13 Z" fill="#E0AC7B" transform="translate(465,200)"/>
<path d="M 0,0 L 1,2 L -2,6 L -21,22 L -21,106 L -29,99 L -29,29 L -50,46 L -64,62 L -67,62 L -67,59 L -12,10 Z" fill="#BD7A4D" transform="translate(381,621)"/>
<path d="M 0,0 L 1,17 L -22,37 L -27,44 L -30,43 L -42,57 L -46,57 L -56,65 L -62,73 L -66,73 L -91,101 L -103,113 L -106,113 L -34,35 L -13,17 L -2,4 Z" fill="#E3AD7A" transform="translate(508,176)"/>
<path d="M 0,0 L 2,0 L 3,6 L 3,76 L -11,60 L -9,10 L -2,2 Z" fill="#E5B27E" transform="translate(330,319)"/>
<path d="M 0,0 L 2,26 L 1,131 L -5,127 L -5,10 L -3,14 L -1,11 Z" fill="#B47449" transform="translate(449,687)"/>
<path d="M 0,0 L 18,17 L 18,134 L 16,151 L 14,152 L 13,15 L 12,48 L 10,50 L 6,12 L 3,9 Z" fill="#C6885E" transform="translate(595,217)"/>
<path d="M 0,0 L 1,3 L 6,4 L 0,7 L -34,37 L 14,85 L 19,87 L 65,136 L 96,163 L 96,166 L 92,165 L -36,39 L -52,50 L -51,45 L -44,38 L 0,2 Z" fill="#532410" transform="translate(721,343)"/>
<path d="M 0,0 L 1,101 L -15,105 L -16,12 L -14,12 L -13,20 L -12,87 L -9,85 L -9,6 L -7,5 L -6,15 L -6,63 L -2,61 L -1,80 Z" fill="#E1AD7F" transform="translate(367,286)"/>
<path d="M 0,0 L 2,26 L 4,21 L 7,40 L 9,40 L 16,57 L 34,73 L 76,95 L 76,97 L 89,102 L 111,117 L 123,127 L 133,143 L 133,148 L 131,148 L 129,142 L 127,142 L 116,127 L 95,111 L 22,69 L 7,49 L 0,30 Z" fill="#E6D2FD" transform="translate(371,472)"/>
<path d="M 0,0 L 0,3 L -7,12 L -4,11 L -4,14 L -36,45 L -41,45 L -48,54 L -51,54 L -52,58 L -76,82 L -88,82 L -4,4 Z" fill="#D49663" transform="translate(235,426)"/>
<path d="M 0,0 L 8,9 L 41,33 L 42,38 L 46,41 L 24,42 L 12,32 L 12,27 L 4,24 L 3,20 L -4,14 L -6,6 L -1,1 Z" fill="#BB7E53" transform="translate(681,467)"/>
<path d="M 0,0 L 3,3 L -12,18 L -9,23 L -12,23 L -2,34 L -3,36 L 0,35 L 5,38 L 6,44 L 17,54 L -19,55 L -17,15 L -7,8 Z" fill="#BB8660" transform="translate(688,455)"/>
<path d="M 0,0 L 3,108 L 1,166 L -1,171 L -7,176 L -8,153 L -5,144 L -5,134 L -9,139 L -9,114 L -7,108 L -6,121 L -3,114 L 0,116 L -1,50 Z" fill="#A6623A" transform="translate(614,609)"/>
<path d="M 0,0 L 69,0 L 192,120 L 191,122 L 181,113 L 113,45 L 87,23 L 71,5 L 55,4 L 73,20 L 70,20 L 50,4 L 49,7 L 46,4 L 37,4 L 42,10 L 33,4 L 31,5 L 33,9 L 25,4 L 18,4 L 21,8 L 17,7 L 15,11 L 19,15 L 0,2 Z" fill="#E2B38A" transform="translate(142,513)"/>
<path d="M 0,0 L 12,8 L 65,59 L 143,140 L 168,163 L 164,165 L 0,1 Z" fill="#80482B" transform="translate(143,515)"/>
<path d="M 0,0 L 5,0 L -1,7 L -94,100 L -101,97 L -50,47 L -27,29 L -27,27 L -35,34 L -37,33 L -4,3 Z" fill="#B97C52" transform="translate(736,515)"/>
<path d="M 0,0 L 9,8 L 7,12 L -20,38 L -22,37 L 4,10 L 5,6 L 0,8 L -37,49 L -43,53 L -44,57 L -64,77 L -69,77 L -61,64 L 0,2 Z" fill="#E7B079" transform="translate(297,361)"/>
<path d="M 0,0 L 2,15 L 4,14 L 4,129 L -1,133 L -3,32 L -3,15 L -1,13 Z" fill="#BA794A" transform="translate(618,641)"/>
<path d="M 0,0 L 1,109 L -63,46 L -66,40 L -42,61 L -42,40 L -40,39 L -39,66 L -30,73 L -29,68 L -27,68 L -27,78 L -17,86 L -17,65 L -15,63 L -15,88 L -2,101 L -1,3 Z" fill="#623322" transform="translate(510,774)"/>
<path d="M 0,0 L 1,243 L -45,274 L -47,273 L -2,242 L -1,1 Z" fill="#A26942" transform="translate(579,201)"/>
<path d="M 0,0 L 3,3 L 6,17 L 8,96 L 3,109 L -4,118 L -12,125 L -18,126 L -18,124 L -2,110 L 4,95 L 4,79 L -2,58 L -8,51 L -3,53 L -1,27 Z" fill="#BD8365" transform="translate(410,346)"/>
<path d="M 0,0 L 13,9 L 50,46 L 56,48 L 59,52 L 62,62 L 64,62 L 63,65 L 30,39 L 9,19 L 4,10 L 9,12 L 8,8 L 2,3 Z" fill="#C68656" transform="translate(301,546)"/>
<path d="M 0,0 L 2,1 L 3,10 L 5,10 L 5,50 L 7,12 L 11,19 L 9,22 L 11,23 L 12,76 L -5,61 L -2,38 Z" fill="#A5623B" transform="translate(456,759)"/>
<path d="M 0,0 L 0,4 L -59,66 L -86,91 L -88,90 L -5,5 Z M -66,88 L -64,88 L -66,93 L -123,148 L -107,149 L -101,143 L -104,148 L -89,150 L -154,150 L -132,128 L -88,91 L -90,95 L -141,139 L -148,148 L -138,149 L -120,130 L -118,131 L -135,148 L -126,148 L -71,95 Z" fill="#B37446" transform="translate(297,359)"/>
<path d="M 0,0 L 11,0 L 21,4 L 30,12 L 35,24 L 35,35 L 30,47 L 21,55 L 11,58 L 11,96 L 7,111 L -3,130 L -11,139 L -39,157 L -35,150 L -13,137 L 2,114 L 4,114 L 7,98 L 8,56 L 28,46 L 31,37 L 31,22 L 28,15 L 16,5 L -2,4 L -9,7 L -14,10 L -22,22 L -15,8 L -6,2 Z" fill="#47EAED" transform="translate(646,403)"/>
<path d="M 0,0 L 1,4 L -6,12 L -57,64 L -132,139 L -135,139 L -133,135 L -27,27 Z" fill="#F1DDB8" transform="translate(509,134)"/>
<path d="M 0,0 L 68,0 L 66,3 L 57,6 L 13,51 L 3,58 L 1,57 L 4,53 L 2,52 L 9,43 L 48,4 L 45,2 L 0,1 Z" fill="#B3754E" transform="translate(815,513)"/>
<path d="M 25,-15 L 26,-11 L -14,30 L -28,39 L -43,54 L -43,51 L -31,37 L -42,47 L -45,46 L -39,38 L -7,6 L -1,2 L 1,5 L -3,12 L -21,30 L 7,3 Z" fill="#ECB984" transform="translate(482,251)"/>
<path d="M 0,0 L 2,1 L 2,193 L -44,193 L -42,191 L -24,190 L -22,173 L -19,173 L -19,191 L 1,191 L -1,189 L -1,67 Z" fill="#7A4A37" transform="translate(440,318)"/>
<path d="M 0,0 L 50,49 L 67,50 L 68,54 L -28,54 L -26,50 L -10,49 L -12,46 L -6,49 L 46,50 L -2,3 L 0,2 Z" fill="#422417" transform="translate(559,459)"/>
<path d="M 0,0 L 1,116 L -66,183 L -137,141 L -136,137 L -136,139 L -69,179 L -65,178 L -2,115 L -1,4 Z" fill="#875537" transform="translate(510,134)"/>
<path d="M 0,0 L 3,10 L 1,80 L 5,92 L 2,154 L 3,199 L -6,207 L -7,186 L -7,164 L -5,164 L -4,183 L -1,182 L -1,4 Z" fill="#874729" transform="translate(568,623)"/>
<path d="M 0,0 L 0,48 L -3,47 L -23,22 L -16,17 L -7,5 Z" fill="#EBBB87" transform="translate(320,330)"/>
<path d="M 0,0 L 2,1 L 3,20 L 6,23 L 6,38 L 5,32 L 3,32 L 5,66 L 8,78 L 8,104 L 12,107 L 16,165 L 20,166 L 11,172 L 1,47 L 1,22 Z" fill="#BC8053" transform="translate(557,277)"/>
<path d="M 0,0 L 7,4 L 4,5 L 3,188 L 0,188 Z" fill="#E2B285" transform="translate(444,321)"/>
<path d="M 0,0 L 2,0 L 2,5 L -8,16 L -61,66 L -80,87 L -85,85 L -85,82 L -75,72 L -66,66 L -23,22 L 0,2 Z" fill="#EBB883" transform="translate(507,217)"/>
<path d="M 0,0 L 7,2 L 10,6 L 10,46 L 4,49 L 3,53 L -10,64 L -8,29 L -6,30 L -6,59 L -2,55 L 0,32 Z" fill="#68382A" transform="translate(679,659)"/>
<path d="M 0,0 L 0,3 L -6,7 L -49,28 L -51,39 L -52,97 L -52,116 L -49,117 L -53,143 L -51,144 L -53,164 L -55,166 L -55,29 L -8,4 Z" fill="#864E35" transform="translate(440,590)"/>
<path d="M 0,0 L 3,1 L 9,21 L 9,67 L -2,75 L -12,91 L -13,114 L -9,125 L -3,133 L 6,141 L 25,147 L 26,150 L 17,150 L -2,140 L -6,134 L -10,134 L -16,119 L -17,97 L -15,87 L -11,79 L 5,64 L 6,21 L 4,21 Z" fill="#5893A4" transform="translate(484,626)"/>
<path d="M 0,0 L 77,0 L 84,17 L 101,39 L 158,73 L 158,75 L 154,76 L 106,48 L 84,26 L 78,15 L 75,3 L 3,3 Z" fill="#BE8E88" transform="translate(280,513)"/>
<path d="M 0,0 L 3,38 L -33,37 L -2,9 L -2,1 Z" fill="#945C4C" transform="translate(353,472)"/>
<path d="M 0,0 L 13,11 L 91,56 L 92,3 L 95,0 L 95,63 L 20,21 L 10,14 L 0,2 Z" fill="#7B3D92" transform="translate(398,513)"/>
<path d="M 0,0 L 3,1 L 4,16 L 8,27 L 16,38 L 26,45 L 26,176 L 23,174 L 22,47 L 10,37 L 8,38 L 5,33 L 0,18 L -1,1 Z" fill="#719FA3" transform="translate(467,335)"/>
<path d="M 0,0 L 3,3 L -25,32 L -122,127 L -124,128 L -123,124 L -56,56 Z" fill="#F3CFA0" transform="translate(292,354)"/>
<path d="M 0,0 L 10,9 L 8,81 L 5,78 L -2,8 Z" fill="#E9B67F" transform="translate(569,191)"/>
<path d="M 0,0 L 1,186 L 48,186 L 48,188 L -45,188 L -46,190 L -47,186 L -1,186 L -1,12 Z" fill="#3A170A" transform="translate(443,325)"/>
<path d="M 0,0 L 64,1 L 4,2 L -33,36 L -129,134 L -133,135 L -131,131 Z" fill="#E2AF87" transform="translate(814,514)"/>
<path d="M 0,0 L 1,10 L -2,17 L -18,33 L -18,43 L -20,45 L -21,126 L -25,129 L -25,34 L -9,20 L -1,2 Z" fill="#C4C8B9" transform="translate(556,346)"/>
<path d="M 0,0 L 2,1 L -7,8 L -8,256 L -11,258 L -10,3 L -1,1 Z" fill="#6CF3F9" transform="translate(524,365)"/>
<path d="M 0,0 L 12,13 L 0,5 L -4,7 L -2,11 L 9,22 L 14,22 L 21,27 L 21,34 L 13,32 L 12,36 L 18,44 L 14,42 L 15,50 L 9,72 L 6,71 L 9,61 L 9,42 L -2,22 L -14,13 L -9,8 Z" fill="#A17158" transform="translate(684,381)"/>
<path d="M 0,0 L 2,0 L 2,12 L -6,33 L -14,42 L -25,49 L -40,52 L -41,156 L -43,156 L -43,50 L -28,46 L -12,35 L -6,25 L -1,1 Z" fill="#AB7959" transform="translate(556,724)"/>
<path d="M 0,0 L 91,0 L 91,3 L 89,3 L 89,36 L 86,33 L 86,18 L 88,17 L 87,6 L 84,3 L 15,3 L 17,7 L 10,5 L 39,25 L 39,27 L 53,34 L 51,35 L 27,22 L 0,2 Z" fill="#CF9381" transform="translate(400,513)"/>
<path d="M 0,0 L 19,14 L 114,109 L 111,110 L 100,102 L 77,75 L 51,51 L 51,48 L 47,47 L 43,41 L 15,16 L 12,19 L 9,18 L -5,5 L -4,2 Z" fill="#9B664B" transform="translate(684,385)"/>
<path d="M 0,0 L 5,1 L 4,3 L -52,31 L -52,166 L -54,165 L -55,34 L -58,33 L -55,30 L -57,27 L -52,27 L -5,2 Z" fill="#330E09" transform="translate(436,588)"/>
<path d="M 0,0 L 5,1 L -1,8 L -7,14 L -9,13 L -36,42 L -50,51 L -75,74 L -77,73 L -51,47 L -49,42 L -21,16 L -6,6 Z" fill="#C48556" transform="translate(713,516)"/>
<path d="M 0,0 L 1,8 L -3,13 L -49,55 L -92,100 L -96,97 L -89,89 L -84,88 L -83,85 L -65,71 L -63,65 L -5,6 Z" fill="#D29766" transform="translate(508,198)"/>
<path d="M 0,0 L 20,0 L 18,4 L -40,40 L -42,39 L -31,34 L -30,27 L -4,4 Z" fill="#916754" transform="translate(601,516)"/>
<path d="M 0,0 L 1,110 L -15,115 L -31,127 L -70,77 L -72,77 L -74,71 L -70,73 L -31,121 L -16,110 L -1,107 L -1,1 Z" fill="#9E6648" transform="translate(369,280)"/>
<path d="M 0,0 L 3,1 L 4,7 L -48,58 L -37,35 L 0,2 Z" fill="#C08262" transform="translate(327,446)"/>
<path d="M 0,0 L 10,9 L 5,18 L 1,22 L -1,21 L 1,17 L -17,35 L -28,41 L 3,9 L -6,16 L -10,16 L -60,64 L -63,66 L -62,62 Z" fill="#D19976" transform="translate(325,395)"/>
<path d="M 0,0 L 4,64 L 3,143 L 11,150 L 19,166 L 19,186 L 17,172 L 13,161 L 7,153 L -1,146 L -23,139 L -23,136 L -13,136 L 0,141 L 0,25 Z" fill="#C28A5A" transform="translate(536,161)"/>
<path d="M 0,0 L 75,0 L 75,2 L 3,2 L -8,26 L -25,44 L -77,75 L -83,75 L -80,72 L -37,48 L -24,38 L -10,21 L -3,7 Z" fill="#D3B397" transform="translate(668,513)"/>
<path d="M 0,0 L 5,1 L 20,12 L 47,40 L 133,117 L 135,123 L 132,123 L 34,29 L 10,7 L 1,2 Z" fill="#975937" transform="translate(211,513)"/>
<path d="M 0,0 L 96,0 L 94,5 L 83,16 L 1,63 L 3,55 L 40,37 L 45,32 L 88,7 L 91,2 L 0,1 Z" fill="#667370" transform="translate(531,513)"/>
<path d="M 0,0 L 2,0 L 3,23 L 3,181 L 0,183 L 0,132 L -2,130 L -49,130 L -49,128 L -1,129 Z" fill="#0C374A" transform="translate(493,381)"/>
<path d="M 0,0 L 7,0 L -5,11 L -8,18 L 12,0 L 14,1 L -13,24 L -22,36 L -43,54 L -47,61 L -63,77 L -63,74 L -20,30 L -18,25 L -25,27 L -25,30 L -64,69 L -64,66 L -7,8 Z M -18,21 L -19,23 L -17,23 Z" fill="#A9693D" transform="translate(816,516)"/>
<path d="M 0,0 L 28,17 L 42,35 L 41,37 L 39,36 L 38,32 L 20,16 L 4,8 L 3,111 L 1,113 L 0,107 Z" fill="#C18962" transform="translate(444,590)"/>
<path d="M 0,0 L 2,0 L 1,78 L 6,175 L -2,175 L -2,152 L 0,159 L 2,156 L -2,61 Z" fill="#C28455" transform="translate(461,334)"/>
<path d="M 0,0 L 5,2 L 12,10 L 16,11 L 12,4 L 16,5 L 36,25 L 36,29 L 54,43 L 63,56 L 54,53 L 48,46 L 43,44 L 0,1 Z" fill="#BB7C51" transform="translate(691,384)"/>
<path d="M 0,0 L 1,3 L -6,17 L -22,35 L -78,68 L -22,96 L -24,100 L -82,71 L -80,70 L -81,67 L -31,40 L -7,16 L -5,10 Z" fill="#43200D" transform="translate(664,519)"/>
<path d="M 0,0 L 1,8 L -64,73 L -68,72 L -1,1 Z" fill="#ECBB89" transform="translate(508,241)"/>
<path d="M 0,0 L 3,4 L -13,16 L -15,23 L -50,57 L -59,63 L -61,62 L -60,58 L -11,11 L -9,6 Z" fill="#B6744A" transform="translate(764,608)"/>
<path d="M 0,0 L 0,3 L -8,13 L 4,3 L -10,23 L -32,43 L -43,43 L -4,4 Z" fill="#9A624B" transform="translate(328,466)"/>
<path d="M 0,0 L 2,11 L 2,79 L -3,81 L -5,5 Z" fill="#EDBC87" transform="translate(357,292)"/>
<path d="M 0,0 L 3,1 L -4,11 L -65,73 L -67,74 L -63,64 L -2,1 Z" fill="#E3AD75" transform="translate(294,357)"/>
<path d="M 0,0 L 5,5 L 3,5 L 2,40 L 4,40 L 3,66 L 5,85 L 3,162 L 1,162 L 0,129 Z" fill="#F0CCA3" transform="translate(513,134)"/>
<path d="M 0,0 L 63,0 L 63,2 L 4,3 L -99,105 L -102,104 L -1,2 Z" fill="#B98D76" transform="translate(747,513)"/>
<path d="M 0,0 L 30,27 L 15,25 L 16,27 L 0,27 Z" fill="#B5815D" transform="translate(534,482)"/>
<path d="M 0,0 L 1,3 L -52,58 L -83,84 L -104,106 L -107,106 L -96,92 L -90,90 L -83,80 L -68,69 L -58,56 L -1,2 Z" fill="#CF935E" transform="translate(316,382)"/>
<path d="M 0,0 L 5,0 L 8,3 L 8,0 L 12,2 L 52,36 L 54,37 L 52,34 L 64,41 L 68,47 L 64,51 L 4,5 L 2,1 Z" fill="#D4955F" transform="translate(183,516)"/>
<path d="M 0,0 L 11,8 L 56,52 L 89,26 L 87,33 L 65,49 L 24,86 L 20,87 L 54,55 L 0,2 Z" fill="#552613" transform="translate(292,591)"/>
<path d="M 0,0 L 2,8 L 3,126 L 1,127 L -2,108 L -3,8 Z" fill="#9C654A" transform="translate(418,338)"/>
<path d="M 0,0 L 2,2 L -45,28 L -69,48 L -77,61 L -83,77 L -87,119 L -89,120 L -88,81 L -81,60 L -71,46 L -56,31 L -10,5 Z" fill="#51EEF2" transform="translate(603,559)"/>
<path d="M 0,0 L 2,1 L -9,12 L -39,38 L -69,76 L -120,126 L -119,122 L -100,105 L -98,100 L -84,87 L -82,82 L -71,74 L -33,28 L -3,2 Z" fill="#9E5B35" transform="translate(822,543)"/>
<path d="M -7,6 L -3,9 L -41,38 L -57,54 L -54,53 L -54,56 L -70,72 L -77,67 L -76,65 L -56,51 L -34,26 L -12,9 Z" fill="#673A2C" transform="translate(721,552)"/>
<path d="M 0,0 L 2,0 L 5,19 L 10,29 L 24,42 L 22,73 L 18,53 L 20,53 L 21,46 L 4,29 L -2,17 L -2,6 L -47,34 L -46,31 L -6,4 Z" fill="#938B76" transform="translate(607,427)"/>
<path d="M 0,0 L 2,0 L 1,4 L -17,15 L -29,26 L -37,39 L -42,62 L -43,99 L -46,101 L -46,55 L -41,39 L -27,18 L -14,8 Z" fill="#A6AEA2" transform="translate(577,591)"/>
<path d="M 0,0 L 2,2 L 2,9 L 5,11 L 7,26 L 7,80 L 5,84 L 4,56 L 3,66 L 0,59 L -1,6 Z" fill="#B07759" transform="translate(433,362)"/>
<path d="M 0,0 L 16,15 L 9,11 L 11,54 L 4,59 L 4,52 L 2,52 L 0,2 Z" fill="#A6694A" transform="translate(687,310)"/>
<path d="M 0,0 L 2,1 L 2,171 L 0,172 L -2,130 L 0,14 Z" fill="#925F43" transform="translate(613,235)"/>
<path d="M 0,0 L 2,0 L 6,42 L 6,81 L 12,81 L 12,37 L 15,82 L -1,82 L -5,16 L -2,32 L 0,81 L 4,81 L 0,11 Z" fill="#B1764F" transform="translate(473,427)"/>
<path d="M 0,0 L 19,16 L 83,51 L 104,67 L 103,69 L 97,66 L 87,58 L 17,19 L 0,4 Z" fill="#AB8AF0" transform="translate(383,531)"/>
<path d="M 0,0 L 12,0 L 21,6 L 28,16 L 28,27 L 25,35 L 9,45 L 0,45 L -8,41 L -16,29 L -16,15 L -12,8 L -4,1 Z M 0,3 L -9,9 L -14,18 L -14,26 L -11,33 L 0,42 L 10,42 L 19,37 L 25,28 L 25,17 L 20,9 L 14,4 L 8,3 Z" fill="#C79EF6" transform="translate(367,410)"/>
<path d="M 0,0 L 4,2 L 3,103 L 2,128 L 0,130 Z" fill="#8B5B46" transform="translate(642,622)"/>
<path d="M 0,0 L 92,0 L 91,2 L 4,3 L 3,58 L 0,62 Z" fill="#B7A396" transform="translate(531,514)"/>
<path d="M 0,0 L 2,2 L 2,51 L -16,63 L -16,18 L -14,18 L -13,43 L -7,42 L -7,45 L -4,42 L -4,46 L -1,44 Z" fill="#9A6041" transform="translate(601,375)"/>
<path d="M 0,0 L 1,209 L 0,212 L -2,211 L -3,179 L -5,180 L -4,154 L -1,154 L -1,24 Z" fill="#79452E" transform="translate(579,603)"/>
<path d="M 0,0 L 61,0 L 140,79 L 138,80 L 61,4 L 1,2 Z" fill="#DCAF8B" transform="translate(215,513)"/>
<path d="M 0,0 L 0,152 L -2,122 L -1,2 Z" fill="#502F27" transform="translate(441,595)"/>
<path d="M 0,0 L 2,0 L 4,167 L 0,165 Z" fill="#330C01" transform="translate(615,240)"/>
<path d="M 0,0 L 2,120 L 0,124 L -4,124 L -4,94 L -2,99 L -1,94 L -1,26 Z" fill="#A66945" transform="translate(589,267)"/>
<path d="M 0,0 L 25,23 L -2,23 L -1,17 Z" fill="#B57D57" transform="translate(674,486)"/>
<path d="M 0,0 L 2,2 L 80,1 L 76,5 L 2,5 L 1,9 L -3,5 L -1,3 Z" fill="#411B15" transform="translate(278,508)"/>
<path d="M 0,0 L 4,3 L 2,7 L -58,63 L -60,62 L -55,56 L -32,32 Z" fill="#EAB27B" transform="translate(317,384)"/>
<path d="M 0,0 L 10,0 L 19,5 L 26,14 L 26,30 L 16,42 L 8,45 L 0,45 L -7,42 L -15,34 L -17,19 L -13,8 L -7,5 L -6,2 Z M -1,3 L -9,8 L -14,15 L -15,26 L -8,38 L 0,42 L 11,42 L 24,29 L 24,17 L 20,10 L 10,3 Z" fill="#4FEFF1" transform="translate(647,410)"/>
<path d="M 0,0 L 3,14 L 3,21 L -1,24 L 2,32 L 2,60 L 0,42 L -2,43 L -4,39 L -8,43 L -10,42 L -10,37 L -8,37 L -8,15 L -5,11 L -4,13 L -3,3 Z" fill="#74402D" transform="translate(429,723)"/>
<path d="M 0,0 L 3,7 L 5,7 L 44,57 L 33,46 L 29,48 L -54,131 L -54,128 L 30,44 L -1,4 Z" fill="#4A1B08" transform="translate(294,350)"/>
<path d="M 0,0 L 12,0 L 20,4 L 28,15 L 28,26 L 24,34 L 12,43 L -1,43 L -7,40 L -15,29 L -16,16 L -13,9 L -6,2 Z M 0,2 L -9,8 L -13,16 L -13,27 L -9,34 L 1,41 L 17,38 L 25,27 L 25,15 L 21,8 L 11,2 Z" fill="#5BEBF2" transform="translate(506,321)"/>
<path d="M 0,0 L 14,0 L 27,9 L 29,29 L 27,29 L 25,35 L 19,41 L 0,43 L -6,40 L -12,33 L -14,13 L -8,5 Z M 1,2 L -8,8 L -12,15 L -12,27 L -9,33 L 2,41 L 13,41 L 22,35 L 26,28 L 26,14 L 22,8 L 12,2 Z" fill="#42E8EC" transform="translate(505,709)"/>
<path d="M 0,0 L 1,3 L 6,4 L -34,36 L -31,42 L -38,40 L -52,50 L -51,45 L -44,38 L 0,2 Z" fill="#39180C" transform="translate(721,343)"/>
<path d="M 0,0 L 4,11 L 4,81 L -10,85 L -25,93 L -21,86 L -7,82 L -7,80 L 2,80 L -1,16 Z" fill="#9F6D56" transform="translate(646,305)"/>
<path d="M 0,0 L 1,3 L 76,2 L 75,6 L 0,6 Z" fill="#502917" transform="translate(668,507)"/>
<path d="M 0,0 L 0,70 L -6,66 L -5,5 Z" fill="#995731" transform="translate(352,649)"/>
<path d="M 0,0 L 2,0 L 2,3 L -2,7 L -4,16 L -10,19 L -27,38 L -32,34 L -21,18 L -4,4 Z" fill="#64372A" transform="translate(695,600)"/>
<path d="M 0,0 L 4,1 L 6,5 L 55,45 L 55,47 L 48,45 L 9,15 L 6,11 L 7,8 L 0,2 Z" fill="#CA8C59" transform="translate(181,516)"/>
<path d="M 0,0 L 2,2 L 10,77 L 10,87 L 6,94 L 5,64 L 2,64 L 0,42 Z" fill="#CB915D" transform="translate(565,190)"/>
<path d="M 0,0 L 1,14 L -6,22 L -10,26 L -13,25 L -2,14 L -1,9 L -40,50 L -59,65 L -61,64 L 0,6 Z" fill="#D2996B" transform="translate(508,149)"/>
<path d="M 0,0 L 2,0 L 1,4 L -3,9 L -35,42 L -55,58 L -69,75 L -72,75 L -38,38 Z" fill="#EDDEBA" transform="translate(368,277)"/>
<path d="M 0,0 L 3,1 L -77,77 L -83,85 L -91,92 L -94,90 L -86,85 L -57,54 L -30,31 L -27,25 L -19,19 L -18,15 L -2,3 Z" fill="#A7673D" transform="translate(718,516)"/>
<path d="M 0,0 L 5,1 L 8,35 L 6,43 L 6,84 L 4,85 L 2,19 L 0,20 Z" fill="#AC6D44" transform="translate(452,652)"/>
<path d="M 0,0 L 2,0 L 0,4 L -83,87 L -84,91 L -86,92 L -88,88 Z" fill="#6C351D" transform="translate(323,392)"/>
<path d="M 0,0 L 2,1 L -13,20 L -11,20 L -17,33 L -20,36 L -35,36 L -19,18 L -16,18 L -15,13 L -9,6 L -5,5 Z" fill="#B07351" transform="translate(296,473)"/>
<path d="M 0,0 L 2,0 L 1,5 L -11,18 L -53,59 L -59,64 L -61,64 L -59,60 L -5,6 Z" fill="#DCAD8B" transform="translate(508,254)"/>
<path d="M 0,0 L 0,90 L -2,91 L -3,83 L -3,11 L -1,1 Z" fill="#B87C56" transform="translate(588,278)"/>
<path d="M 0,0 L 8,3 L 6,46 L 4,47 L 3,44 L 0,46 Z" fill="#C68755" transform="translate(615,610)"/>
<path d="M 0,0 L 35,29 L 27,36 L 21,32 L 21,30 L 24,30 L 21,25 L 11,21 L 5,13 L 6,11 L 11,14 L 12,11 L 0,3 Z" fill="#B27046" transform="translate(333,598)"/>
<path d="M 0,0 L 2,239 L 5,236 L 5,242 L 0,245 Z" fill="#49CEDF" transform="translate(516,373)"/>
<path d="M 0,0 L 2,2 L -3,4 Z M -5,5 L -4,7 L -6,6 Z M -7,7 L -6,13 L -42,50 L -50,51 L -37,36 L -9,11 L -9,8 Z" fill="#AD6E48" transform="translate(267,458)"/>
<path d="M 0,0 L 3,155 L 0,157 L -1,14 Z" fill="#9E5B30" transform="translate(622,613)"/>
<path d="M 0,0 L 3,0 L 4,11 L 11,24 L 11,28 L 4,25 L -2,16 L -15,11 L -10,7 Z" fill="#BD8760" transform="translate(602,433)"/>
<path d="M -4,3 L -2,3 L -4,7 L -14,16 L -17,15 Z M -18,16 L -17,20 L -22,29 L -58,61 L -60,60 L -19,17 Z" fill="#CB8D5E" transform="translate(696,529)"/>
<path d="M 0,0 L 2,1 L 2,38 L 27,14 L 30,17 L -3,50 L -7,52 L 0,38 Z" fill="#62301D" transform="translate(589,762)"/>
<path d="M 0,0 L 8,1 L 9,5 L 12,4 L 25,25 L 27,25 L 28,30 L 32,33 L 32,35 L 28,33 L 0,4 Z" fill="#9A654B" transform="translate(695,413)"/>
<path d="M 0,0 L 3,97 L 1,97 L 1,192 L -1,152 L -1,8 Z" fill="#263C46" transform="translate(530,381)"/>
<path d="M 0,0 L 19,18 L 14,18 L 0,5 L -42,47 L -52,56 L -55,55 Z" fill="#D8AB96" transform="translate(335,454)"/>
<path d="M 0,0 L 2,135 L 0,138 L -1,116 L -1,50 Z" fill="#965429" transform="translate(614,609)"/>
<path d="M 0,0 L 4,1 L 4,3 L -71,53 L -73,51 L -30,22 L -27,22 L -24,15 L -8,5 Z" fill="#3C1B0E" transform="translate(605,424)"/>
<path d="M 0,0 L 1,49 L 7,49 L 17,56 L 23,65 L 25,85 L 22,91 L 20,91 L 22,71 L 16,59 L 11,54 L -2,51 L -1,25 Z" fill="#3CE5EA" transform="translate(516,653)"/>
<path d="M 0,0 L 2,0 L 0,5 L -57,60 L -41,61 L -35,55 L -38,60 L -23,62 L -73,62 L -70,57 L -54,42 L -52,43 L -69,60 L -60,60 L -5,7 Z" fill="#B47648" transform="translate(231,447)"/>
<path d="M 0,0 L 2,14 L 2,102 L 1,119 L -3,115 L -4,102 L -3,89 L 0,86 Z" fill="#92512B" transform="translate(449,699)"/>
<path d="M 0,0 L 3,0 L 1,4 L -22,23 L -61,45 L -67,45 L -21,18 L -8,8 Z" fill="#E3CEB4" transform="translate(652,543)"/>
<path d="M 0,0 L 2,0 L 3,21 L -15,22 L -2,6 L -17,21 L -21,20 L -2,4 Z" fill="#A6695B" transform="translate(349,487)"/>
<path d="M 0,0 L 20,15 L 63,39 L 63,41 L 59,42 L 11,14 L 0,4 Z" fill="#B98199" transform="translate(375,547)"/>
<path d="M 0,0 L 1,74 L -45,105 L -47,104 L -2,73 L -1,17 Z" fill="#97603F" transform="translate(579,370)"/>
<path d="M 0,0 L 2,0 L -2,17 L -2,33 L 4,48 L 2,62 L -3,41 L -7,43 L -7,5 L -3,3 L -3,6 L -1,6 L -1,1 Z" fill="#B18265" transform="translate(470,706)"/>
<path d="M 0,0 L 2,2 L 34,4 L 33,6 L -73,6 L -73,4 L -2,4 Z" fill="#3D1907" transform="translate(211,507)"/>
<path d="M 0,0 L 7,3 L 7,5 L 36,25 L 46,41 L 46,46 L 44,46 L 42,40 L 40,40 L 29,25 L -2,4 L 0,3 Z" fill="#D5D6FD" transform="translate(458,574)"/>
<path d="M 0,0 L 2,1 L -65,66 L -75,80 L -91,96 L -93,96 L -91,92 L -67,66 L -2,1 Z" fill="#98562F" transform="translate(818,535)"/>
<path d="M 0,0 L 1,5 L -15,9 L -30,20 L -39,37 L -43,36 L -41,27 L -30,14 L -14,3 Z" fill="#4A7078" transform="translate(510,295)"/>
<path d="M 0,0 L 20,16 L 24,21 L 22,23 L 54,48 L 47,46 L 48,49 L 43,47 L 42,43 L 11,17 L 9,13 L 5,12 L 4,10 L 7,10 L -1,3 Z" fill="#92532E" transform="translate(268,618)"/>
<path d="M 0,0 L 2,0 L 0,21 L -6,33 L -14,42 L -29,51 L -42,53 L -42,49 L -28,46 L -12,35 L -6,25 L -1,1 Z" fill="#CCC1AD" transform="translate(556,724)"/>
<path d="M 0,0 L 1,2 L -5,9 L -50,46 L -64,62 L -67,62 L -67,59 L -12,10 Z" fill="#EABB93" transform="translate(381,621)"/>
<path d="M 0,0 L 4,0 L 56,52 L 52,54 L 0,2 Z" fill="#703C23" transform="translate(255,626)"/>
<path d="M 0,0 L 60,0 L 51,2 L 69,18 L 66,18 L 46,2 L 45,5 L 42,2 L 33,2 L 38,8 L 29,2 L 27,3 L 29,7 L 21,2 L 14,2 L 17,6 L 13,5 L 11,9 L 15,13 L 3,3 Z" fill="#DFA973" transform="translate(146,515)"/>
<path d="M 0,0 L 4,1 L 50,50 L 81,77 L 81,80 L 77,79 L 0,1 Z" fill="#6E3B25" transform="translate(736,429)"/>
<path d="M 0,0 L -4,9 L -75,79 L -82,80 L -32,34 L -4,4 Z" fill="#C0814F" transform="translate(266,402)"/>
<path d="M 0,0 L 2,4 L 1,9 L 4,7 L 9,23 L 12,17 L 12,29 L 14,31 L -1,31 L -1,19 Z" fill="#905946" transform="translate(427,478)"/>
<path d="M 0,0 L 4,1 L 5,25 L 4,47 L -1,52 L -1,22 Z" fill="#C78A63" transform="translate(456,602)"/>
<path d="M 0,0 L 2,1 L -10,14 L -76,77 L -78,77 L -77,74 L -22,23 L -4,3 Z" fill="#834222" transform="translate(789,591)"/>
<path d="M 0,0 L 10,0 L 26,7 L 34,14 L 42,30 L 41,50 L 40,36 L 36,25 L 30,17 L 22,10 L 0,3 Z" fill="#718E8E" transform="translate(513,297)"/>
<path d="M 0,0 L 2,1 L 3,20 L 6,23 L 6,38 L 5,32 L 3,32 L 8,84 L 4,87 L 1,22 Z" fill="#C69264" transform="translate(557,277)"/>
<path d="M 0,0 L 6,2 L 43,34 L 55,46 L 57,52 L 54,52 L 23,21 L 0,2 Z" fill="#A2613B" transform="translate(289,584)"/>
<path d="M 0,0 L 2,0 L -1,9 L -26,33 L -29,33 L -42,48 L -46,47 L -13,13 Z" fill="#CD936B" transform="translate(259,461)"/>
<path d="M 0,0 L 1,12 L 3,12 L 6,20 L -1,48 L -3,48 L -3,22 L -2,16 L 0,16 L -2,3 L -5,5 L -6,3 Z" fill="#8A513B" transform="translate(404,611)"/>
<path d="M 0,0 L 4,1 L 13,11 L 21,16 L 21,19 L 26,21 L 55,46 L 51,48 L 34,31 L -1,6 L -1,3 L 5,5 Z" fill="#B27244" transform="translate(262,599)"/>
<path d="M 0,0 L 1,5 L 3,5 L 3,48 L -14,64 L -15,62 L -7,54 L -7,51 L -2,48 L 1,41 L -1,38 L -1,11 Z" fill="#A98A78" transform="translate(487,642)"/>
<path d="M 0,0 L 47,0 L 48,3 L 51,2 L 52,53 L 49,55 L 49,4 L 47,2 L 0,2 Z" fill="#393940" transform="translate(444,509)"/>
<path d="M 0,0 L 7,25 L 13,33 L 22,41 L 41,47 L 42,50 L 33,50 L 14,40 L 10,34 L 6,34 L 0,19 L -1,5 Z" fill="#709C9D" transform="translate(468,726)"/>
<path d="M 0,0 L 63,57 L 53,51 L 23,24 L 20,24 L 21,26 L 9,18 L 12,16 L 0,2 Z" fill="#9C5E35" transform="translate(302,557)"/>
<path d="M 0,0 L 56,29 L 41,24 L 32,19 L 32,17 L 23,14 L 22,18 L 21,13 L 15,10 L 15,8 L 3,3 L 0,36 Z" fill="#DAAB83" transform="translate(583,591)"/>
<path d="M 0,0 L 3,3 L -14,17 L -14,48 L -16,55 L -19,55 L -17,15 L -7,8 Z" fill="#C7AE93" transform="translate(688,455)"/>
<path d="M 0,0 L 2,2 L -22,26 L -31,40 L -41,40 L -27,24 L -11,13 L -7,6 Z" fill="#945A44" transform="translate(343,469)"/>
<path d="M 0,0 L 3,2 L 3,7 L 5,6 L 6,25 L 6,45 L 0,40 Z" fill="#D39F6D" transform="translate(544,270)"/>
<path d="M 0,0 L 2,0 L 3,8 L 3,92 L 1,93 L 0,62 Z" fill="#D19D6B" transform="translate(351,298)"/>
<path d="M 0,0 L 2,4 L 0,14 L 2,14 L 4,19 L 3,35 L -5,42 L -5,23 L -1,1 Z" fill="#985637" transform="translate(540,815)"/>
<path d="M 0,0 L 2,0 L 3,29 L -7,20 L -7,9 L -9,8 L -1,1 Z" fill="#9A5630" transform="translate(329,670)"/>
<path d="M 0,0 L 5,1 L 4,3 L -39,25 L -41,22 L -37,18 L -5,2 Z" fill="#381917" transform="translate(436,588)"/>
<path d="M 0,0 L 2,1 L -7,10 L -58,57 L -60,57 L -56,48 L -41,34 L -37,35 L -38,32 L -8,9 L -8,6 L -1,1 Z" fill="#B27349" transform="translate(708,516)"/>
<path d="M 0,0 L 1,11 L -2,21 L -14,34 L -23,36 L -23,66 L -26,64 L -26,34 L -11,26 L -5,19 L -1,6 Z" fill="#B186ED" transform="translate(401,425)"/>
<path d="M 0,0 L 3,67 L 3,86 L 1,90 L -1,1 Z" fill="#C79160" transform="translate(342,308)"/>
<path d="M 0,0 L 1,3 L -6,17 L -22,35 L -78,68 L -79,71 L -82,70 L -80,70 L -81,67 L -31,40 L -7,16 L -5,10 Z" fill="#232E30" transform="translate(664,519)"/>
<path d="M 0,0 L 2,1 L 7,118 L 5,118 L 0,22 Z" fill="#C18252" transform="translate(448,391)"/>
<path d="M 0,0 L 2,8 L 4,76 L 2,77 L -1,58 L -1,21 Z" fill="#935B52" transform="translate(417,388)"/>
<path d="M 0,0 L 24,14 L 23,17 L 2,4 L 2,63 L 0,64 Z" fill="#CD9773" transform="translate(373,277)"/>
<path d="M 0,0 L 3,0 L 4,11 L 33,41 L 31,43 L -5,7 L -5,4 L -2,4 Z" fill="#6C3823" transform="translate(319,679)"/>
<path d="M 0,0 L 2,1 L -39,38 L -63,65 L -33,28 L -3,2 Z" fill="#874724" transform="translate(822,543)"/>
<path d="M 0,0 L 4,14 L 3,19 L 6,20 L 2,46 L 4,47 L 2,67 L 0,69 Z" fill="#8D5A45" transform="translate(385,687)"/>
<path d="M 0,0 L 2,0 L 1,4 L -17,15 L -29,26 L -40,42 L -41,39 L -36,29 L -27,18 L -14,8 Z" fill="#D8CFC2" transform="translate(577,591)"/>
<path d="M 0,0 L 2,4 L 2,55 L -1,118 L -1,54 Z" fill="#AA7049" transform="translate(578,315)"/>
<path d="M 0,0 L 91,0 L 91,3 L 0,2 Z" fill="#D8B39A" transform="translate(400,513)"/>
<path d="M 0,0 L 0,3 L -7,11 L -15,19 L -19,19 L -44,47 L -56,59 L -59,59 L -3,3 Z" fill="#B97D50" transform="translate(461,230)"/>
<path d="M 0,0 L 32,28 L 55,51 L 54,53 L -1,1 Z" fill="#81462B" transform="translate(296,591)"/>
<path d="M 0,0 L 2,0 L 2,63 L -1,62 L -1,3 Z" fill="#668C9C" transform="translate(491,513)"/>
<path d="M 0,0 L 2,0 L 0,5 L -7,16 L -13,32 L -17,74 L -19,75 L -18,36 L -11,15 L -1,1 Z" fill="#5FF1F7" transform="translate(533,604)"/>
<path d="M 0,0 L 1,23 L -45,23 L -43,21 L -25,20 L -23,3 L -20,3 L -20,21 L 0,21 Z" fill="#582D2E" transform="translate(441,488)"/>
<path d="M 0,0 L 2,0 L 0,4 L -26,31 L -60,64 L -63,66 L -62,62 Z" fill="#E6B794" transform="translate(325,395)"/>
<path d="M 0,0 L 3,0 L 2,26 L -11,11 L -2,2 Z" fill="#E9B783" transform="translate(308,341)"/>
<path d="M 0,0 L 3,1 L 4,16 L 8,27 L 16,38 L 25,44 L 25,47 L 22,47 L 10,37 L 8,38 L 5,33 L 0,18 L -1,1 Z" fill="#BCBDAD" transform="translate(467,335)"/>
<path d="M 0,0 L 3,1 L -27,27 L -40,42 L -48,49 L -51,49 L -40,35 L -34,33 L -27,23 L -12,12 L -6,4 L -2,3 Z" fill="#C08050" transform="translate(260,439)"/>
<path d="M 0,0 L 21,19 L 17,24 L 6,20 L 6,10 L 1,5 Z" fill="#BC7E57" transform="translate(359,598)"/>
<path d="M 0,0 L 1,17 L -1,12 L -4,13 L -6,22 L -8,23 L -9,21 L -11,24 L -14,9 Z" fill="#B58360" transform="translate(576,595)"/>
<path d="M 0,0 L 49,48 L 46,48 L 29,31 L 25,30 L -2,3 L 0,2 Z" fill="#5C301B" transform="translate(559,459)"/>
<path d="M 0,0 L 0,7 L -6,14 L -9,14 L -11,20 L -19,25 L -41,49 L -48,53 L -34,35 L -13,17 L -2,4 Z" fill="#C58A5C" transform="translate(508,176)"/>
<path d="M 0,0 L 11,0 L 21,4 L 30,12 L 34,20 L 33,22 L 25,11 L 11,4 L -2,4 L -9,7 L -14,10 L -22,22 L -15,8 L -6,2 Z" fill="#40E5EA" transform="translate(646,403)"/>
<path d="M 0,0 L 2,10 L 2,96 L 0,96 L -1,1 Z" fill="#CE9867" transform="translate(359,291)"/>
<path d="M 0,0 L 3,0 L 6,11 L 6,72 L 1,72 L 3,69 L 3,22 L 1,7 Z" fill="#61F5F8" transform="translate(504,632)"/>
<path d="M 0,0 L 28,17 L 42,35 L 41,37 L 39,36 L 38,32 L 20,16 L 0,4 Z" fill="#CC9CAD" transform="translate(444,590)"/>
<path d="M 0,0 L 2,1 L -46,29 L -44,21 L -4,1 Z" fill="#49737E" transform="translate(578,547)"/>
<path d="M 0,0 L 2,6 L 3,66 L 2,76 L -2,72 L -1,60 Z" fill="#CA9160" transform="translate(331,319)"/>
<path d="M 0,0 L 35,19 L 50,31 L 49,33 L 43,30 L 33,22 L 0,4 Z" fill="#AB96F2" transform="translate(437,567)"/>
<path d="M 0,0 L 80,1 L 80,34 L 77,31 L 77,16 L 79,15 L 78,4 L 75,1 L 6,1 L 8,5 L 3,3 Z" fill="#D9AB84" transform="translate(409,515)"/>
<path d="M 0,0 L 3,1 L 1,5 L -23,30 L -26,30 L -24,24 L -2,1 Z" fill="#EEBC82" transform="translate(294,357)"/>
<path d="M 0,0 L 4,1 L -2,9 L -40,46 L -42,44 L -2,3 Z" fill="#46211A" transform="translate(757,635)"/>
<path d="M 0,0 L 2,1 L -9,15 L -32,37 L -34,36 L -23,21 L -4,3 Z" fill="#B27048" transform="translate(744,606)"/>
<path d="M 0,0 L 10,15 L 6,13 L 5,32 L 1,43 L -2,42 L 1,32 L -1,5 L 1,5 Z" fill="#8C8981" transform="translate(692,410)"/>
<path d="M 0,0 L 17,11 L 21,24 L 23,24 L 25,29 L 23,45 L 17,20 L -1,2 Z" fill="#527E83" transform="translate(532,690)"/>
<path d="M 0,0 L 4,1 L -3,19 L -1,47 L -3,47 L -7,34 L -7,17 L -3,5 Z" fill="#945993" transform="translate(334,406)"/>
<path d="M 0,0 L 5,1 L 11,7 L 11,10 L 46,43 L 44,45 L 2,3 L -5,8 L -4,3 Z" fill="#3A1709" transform="translate(688,453)"/>
<path d="M 0,0 L 13,0 L 16,3 L 18,15 L 22,20 L 21,24 L 14,17 L 13,12 L 1,3 Z" fill="#A06461" transform="translate(342,516)"/>
<path d="M 0,0 L 2,1 L -56,58 L -58,56 L -2,2 Z" fill="#D49E69" transform="translate(496,235)"/>
<path d="M 0,0 L 1,88 L -1,88 L -2,84 L -1,23 Z" fill="#452620" transform="translate(441,724)"/>
<path d="M 0,0 L 5,1 L 59,54 L 58,56 L 2,1 Z" fill="#D19C75" transform="translate(275,579)"/>
<path d="M 0,0 L 2,3 L -10,15 L -15,16 L -35,32 L -37,31 L -34,26 L -19,17 L -6,3 L -3,3 Z" fill="#623529" transform="translate(742,572)"/>
<path d="M 0,0 L 2,2 L -22,18 L -22,47 L -25,49 L -25,16 Z" fill="#BBBAAF" transform="translate(556,462)"/>
<path d="M 0,0 L 3,12 L 3,43 L 7,42 L 8,44 L -2,44 L -1,10 L 0,42 Z" fill="#DEB68B" transform="translate(515,253)"/>
<path d="M 0,0 L 1,45 L -1,84 L -2,21 Z" fill="#D59F74" transform="translate(585,606)"/>
<path d="M 0,0 L 0,3 L -6,7 L -53,31 L -55,31 L -53,27 L -6,3 Z" fill="#D8AC9A" transform="translate(440,590)"/>
<path d="M 0,0 L 2,1 L -1,2 L -16,26 L -18,44 L -21,40 L -20,24 L -15,14 L -5,3 Z" fill="#448189" transform="translate(488,691)"/>
<path d="M 0,0 L 2,1 L 2,13 L -3,26 L -18,42 L -24,43 L -24,41 L -8,27 L -3,15 Z" fill="#E6B5BB" transform="translate(416,429)"/>
<path d="M 0,0 L 50,48 L 46,48 L 0,3 Z" fill="#5D372A" transform="translate(699,460)"/>
<path d="M 0,0 L 3,4 L 3,19 L 0,33 L -3,34 L -2,1 Z" fill="#814026" transform="translate(526,835)"/>
<path d="M 0,0 L 2,0 L 2,5 L 5,7 L 5,15 L 3,15 L 1,20 L 4,18 L 5,24 L -3,31 L -3,13 L -1,11 Z" fill="#824227" transform="translate(550,814)"/>
<path d="M 0,0 L 0,62 L -2,58 L -1,2 Z" fill="#5E3730" transform="translate(441,595)"/>
<path d="M 0,0 L 3,0 L 1,4 L -39,38 L -39,35 L -33,28 L -4,4 Z" fill="#5B3125" transform="translate(766,516)"/>
<path d="M 0,0 L 0,4 L -40,46 L -57,63 L -57,60 L -5,5 Z" fill="#C78B55" transform="translate(297,359)"/>
<path d="M 0,0 L 2,0 L 1,76 L -2,69 Z" fill="#C89162" transform="translate(461,334)"/>
<path d="M 0,0 L 11,0 L 21,4 L 37,17 L 38,22 L 36,23 L 30,15 L 20,8 L 0,3 Z" fill="#803E7C" transform="translate(372,387)"/>
<path d="M 0,0 L 1,13 L 6,28 L 5,45 L 3,47 L 2,41 L -1,41 L -1,1 Z" fill="#CFA880" transform="translate(466,334)"/>
<path d="M 0,0 L 1,4 L -15,9 L -31,21 L -33,16 L -13,3 Z" fill="#89428C" transform="translate(369,386)"/>
<path d="M 0,0 L 36,37 L 3,10 L 3,5 L -1,1 Z" fill="#A57156" transform="translate(696,393)"/>
<path d="M 0,0 L 6,0 L 6,4 L -8,7 L -20,13 L -27,20 L -28,15 L -19,7 L -8,2 Z" fill="#3B6C75" transform="translate(646,386)"/>
<path d="M 0,0 L 2,0 L 7,78 L 5,80 L 3,66 L 0,14 Z" fill="#B7825A" transform="translate(477,373)"/>
<path d="M 0,0 L 2,1 L 5,29 L 5,43 L 3,47 L 1,47 L 0,36 Z M 2,24 L 3,26 Z" fill="#B0724B" transform="translate(600,228)"/>
<path d="M 0,0 L 3,0 L 3,2 L -35,37 L -45,49 L -47,47 L -45,47 L -32,29 L -15,16 L -5,5 Z" fill="#CA8E5E" transform="translate(494,216)"/>
<path d="M 0,0 L 7,1 L 32,26 L 32,28 L 24,24 L 0,2 Z" fill="#C3834F" transform="translate(206,517)"/>
<path d="M 0,0 L 3,109 L 3,117 L 0,117 Z" fill="#A87453" transform="translate(444,697)"/>
<path d="M 0,0 L 2,4 L 2,56 L 0,58 L -2,41 L -1,28 Z" fill="#955A3B" transform="translate(577,627)"/>
<path d="M 0,0 L 1,10 L -2,17 L -14,31 L -19,35 L -24,35 L -11,23 L -2,3 Z" fill="#E8DBC6" transform="translate(556,346)"/>
<path d="M 0,0 L 2,1 L 2,23 L -5,29 L -6,26 L -9,28 L -10,25 L -8,19 L -5,21 L -2,18 L -1,1 Z" fill="#A4613D" transform="translate(560,808)"/>
<path d="M 0,0 L 53,51 L 50,51 L 40,43 L 2,4 Z" fill="#481C0B" transform="translate(760,455)"/>
<path d="M 0,0 L 0,3 L -6,10 L -13,14 L -39,42 L -43,43 L -4,4 Z" fill="#8E5944" transform="translate(328,466)"/>
<path d="M 0,0 L 0,51 L -5,47 L -2,24 Z" fill="#98542F" transform="translate(456,773)"/>
<path d="M 0,0 L 2,1 L -50,48 L -52,46 L -12,10 Z" fill="#3B160B" transform="translate(369,629)"/>
<path d="M 0,0 L 4,11 L 4,32 L 3,43 L 0,40 L -1,16 Z" fill="#A66E51" transform="translate(646,305)"/>
<path d="M 0,0 L 2,2 L 1,6 L -24,29 L -28,28 Z" fill="#E1BF9B" transform="translate(167,480)"/>
<path d="M 0,0 L 2,39 L -1,38 L -4,28 L -4,1 Z" fill="#B16F81" transform="translate(396,471)"/>
<path d="M 0,0 L 24,15 L 34,25 L 32,28 L 15,13 L 2,5 L 2,3 L -3,2 Z" fill="#AD9BF5" transform="translate(463,574)"/>
<path d="M 0,0 L 2,8 L 6,12 L 6,14 L 2,12 L 1,14 L 16,25 L 0,25 Z" fill="#BD9172" transform="translate(534,484)"/>
<path d="M 0,0 L 2,1 L 2,27 L -2,41 L -5,41 L -1,1 Z" fill="#4E7171" transform="translate(631,470)"/>
<path d="M 0,0 L 2,1 L -44,46 L -46,46 L -44,42 L -27,27 L -25,22 L -1,1 Z" fill="#93512D" transform="translate(840,539)"/>
<path d="M 0,0 L 0,3 L -34,39 L -47,51 L -49,51 L -47,47 Z" fill="#E5BFA2" transform="translate(496,267)"/>
<path d="M 0,0 L 3,38 L -2,37 L -4,9 L -2,9 L -2,1 Z" fill="#8F4F91" transform="translate(353,472)"/>
<path d="M 0,0 L 2,1 L -13,20 L -28,35 L -30,34 L -21,25 L -19,18 L -16,18 L -15,13 L -9,6 L -5,5 Z" fill="#9C5F3E" transform="translate(296,473)"/>
<path d="M 0,0 L 11,8 L 39,36 L 36,37 L 0,2 Z" fill="#51220E" transform="translate(292,591)"/>
<path d="M 0,0 L 2,16 L 0,38 L -3,3 Z" fill="#D49567" transform="translate(462,458)"/>
<path d="M 0,0 L 1,2 L -48,52 L -50,52 L -50,49 L -46,48 L -46,45 L -2,1 Z" fill="#BF8759" transform="translate(486,185)"/>
<path d="M 0,0 L 55,28 L 51,29 L 0,2 Z" fill="#683923" transform="translate(587,588)"/>
<path d="M 0,0 L 5,1 L 14,12 L 21,26 L 22,33 L 19,34 L 15,22 L 0,1 Z" fill="#8EB8F5" transform="translate(484,599)"/>
<path d="M 0,0 L 2,1 L -5,9 L -26,27 L -30,34 L -46,50 L -46,47 L -1,1 Z" fill="#9C5A31" transform="translate(799,543)"/>
<path d="M 0,0 L 2,0 L 2,3 L -44,32 L -43,29 L -3,2 Z" fill="#E4C0A1" transform="translate(604,429)"/>
<path d="M 0,0 L 19,14 L 21,24 L 18,24 L 12,14 L -2,3 Z" fill="#6F736F" transform="translate(672,391)"/>
<path d="M 0,0 L -2,92 L -4,14 L -2,2 Z" fill="#D1B99B" transform="translate(537,380)"/>
<path d="M 0,0 L 3,2 L 1,6 L -26,32 L -28,31 L -2,4 Z" fill="#F1BE85" transform="translate(303,367)"/>
<path d="M 0,0 L 2,1 L 0,10 L -2,10 L -5,21 L -8,19 L -9,7 L -11,6 Z" fill="#A66D52" transform="translate(431,597)"/>
<path d="M 0,0 L 3,1 L 1,3 L 3,6 L -9,18 L -9,14 L -24,27 L -3,3 Z M -2,5 L -4,9 L -1,8 Z M -27,28 L -25,29 L -27,30 Z M -29,30 L -27,31 L -29,32 Z M -31,32 L -29,33 L -31,34 Z M -32,34 L -32,37 L -35,38 L -35,36 Z" fill="#D9A071" transform="translate(442,249)"/>
<path d="M 0,0 L 1,14 L -10,26 L -13,25 L -2,14 L -1,9 L -23,30 L -22,26 L 0,6 Z" fill="#C28758" transform="translate(508,149)"/>
<path d="M 0,0 L -1,66 L -2,1 Z" fill="#A06A50" transform="translate(387,620)"/>
<path d="M 0,0 L 4,1 L 1,1 L 6,47 L 5,54 L 3,51 L 0,35 Z" fill="#CCA5F9" transform="translate(374,458)"/>
<path d="M 0,0 L 6,3 L 57,4 L -15,6 L -14,4 L 2,3 Z" fill="#6B4431" transform="translate(547,505)"/>
<path d="M 0,0 L 2,0 L 0,4 L -35,39 L -38,38 Z" fill="#763E26" transform="translate(323,392)"/>
<path d="M 0,0 L 2,0 L 5,44 L 2,49 L 0,10 Z" fill="#844B34" transform="translate(686,313)"/>
<path d="M 0,0 L 3,68 L 1,68 L 2,72 L 0,72 L -1,60 L -1,7 Z" fill="#C88D5A" transform="translate(455,368)"/>
<path d="M 0,0 L 1,13 L -1,13 L -3,19 L -9,25 L -28,27 L -34,23 L -15,24 L -6,18 L -2,10 Z" fill="#46F0F2" transform="translate(533,725)"/>
<path d="M 0,0 L 1,55 L -1,58 L -1,1 Z" fill="#904D28" transform="translate(615,689)"/>
<path d="M 0,0 L 2,50 L 6,53 L -2,51 L -1,25 Z" fill="#56E6EC" transform="translate(516,653)"/>
<path d="M -1,1 L 0,4 L -28,27 L -35,32 L -38,29 L -18,14 Z" fill="#935B45" transform="translate(721,558)"/>
<path d="M 0,0 L 3,1 L -34,38 L -37,37 Z" fill="#5F2F1E" transform="translate(330,453)"/>
<path d="M 0,0 L 4,1 L -33,32 L -35,32 L -34,29 L -1,1 Z" fill="#F2CBA5" transform="translate(722,348)"/>
<path d="M 0,0 L 1,42 L -6,62 L -9,64 L -1,31 Z" fill="#57F4F6" transform="translate(649,459)"/>
<path d="M 0,0 L 4,0 L 3,4 L -27,33 L -29,32 L -2,2 Z" fill="#D29A62" transform="translate(298,367)"/>
<path d="M 0,0 L 13,9 L 24,22 L 20,24 L 5,7 Z" fill="#502211" transform="translate(314,548)"/>
<path d="M 0,0 L 2,0 L 0,4 L -44,33 L -46,32 L -3,2 Z" fill="#684737" transform="translate(578,442)"/>
<path d="M 0,0 L 0,3 L -34,36 L -44,44 L -41,37 L -5,5 Z" fill="#D49D69" transform="translate(464,257)"/>
<path d="M 0,0 L 2,1 L 2,30 L 7,25 L 9,26 L -2,35 L -1,9 Z M 11,21 L 9,25 Z" fill="#42201A" transform="translate(671,688)"/>
<path d="M 0,0 L 2,1 L -2,6 L -33,39 L -36,39 L -34,35 L -16,16 Z M -37,39 L -36,42 L -41,47 L -44,46 L -39,40 Z" fill="#C3895C" transform="translate(783,547)"/>
<path d="M 0,0 L 8,0 L 3,7 L -15,16 L -6,6 Z" fill="#996B55" transform="translate(610,516)"/>
<path d="M 0,0 L 1,57 L -1,21 L -5,25 L -5,8 L -3,12 L -1,9 Z" fill="#AA7354" transform="translate(439,328)"/>
<path d="M 0,0 L 2,1 L -36,34 L -37,38 L -39,38 L -38,33 L -8,6 Z" fill="#4E2D24" transform="translate(708,355)"/>
<path d="M 0,0 L 2,1 L 2,38 L 1,57 L -1,58 L -1,47 Z" fill="#D09964" transform="translate(449,327)"/>
<path d="M 0,0 L 2,82 L 1,77 L -1,77 Z" fill="#76402C" transform="translate(508,800)"/>
<path d="M 0,0 L 6,6 L 11,7 L 10,10 L -1,18 Z" fill="#572E23" transform="translate(699,675)"/>
<path d="M 0,0 L 2,3 L -24,29 L -28,30 L -26,26 Z" fill="#D9A782" transform="translate(709,619)"/>
<path d="M 0,0 L 8,4 L 4,26 L 0,12 Z" fill="#BB8155" transform="translate(585,593)"/>
<path d="M 0,0 L 0,3 L -30,33 L -32,33 L -30,29 L -8,6 Z" fill="#C1824F" transform="translate(687,556)"/>
<path d="M 0,0 L -2,10 L -33,28 L -35,27 L -31,23 L -14,13 Z" fill="#926E5D" transform="translate(572,540)"/>
<path d="M 0,0 L 2,2 L 6,31 L 6,47 L 4,46 L 0,10 Z" fill="#BF8352" transform="translate(570,325)"/>
<path d="M 0,0 L 1,4 L -17,16 L -30,18 L -30,14 L -16,11 L -7,6 Z" fill="#D9CAB2" transform="translate(544,759)"/>
<path d="M 0,0 L 3,10 L 1,66 L -1,4 Z" fill="#955736" transform="translate(568,623)"/>
<path d="M 0,0 L 26,19 L 24,23 L 17,19 L -1,2 Z" fill="#93512F" transform="translate(815,484)"/>
<path d="M 0,0 L 8,3 L 6,4 L 6,12 L 3,9 L -5,12 L -4,4 L 0,2 Z M -2,12 L -1,15 L -5,18 L -7,17 Z" fill="#B97E6F" transform="translate(345,469)"/>
<path d="M 0,0 L 2,1 L -1,5 L -13,14 L -38,40 L -40,39 L -5,5 Z" fill="#B37853" transform="translate(318,412)"/>
<path d="M 0,0 L 7,4 L 8,8 L 24,21 L 20,23 L 4,11 L 7,10 L -1,3 Z" fill="#AA6940" transform="translate(268,618)"/>
<path d="M 0,0 L 2,1 L 4,28 L -1,34 L -1,5 Z" fill="#C68655" transform="translate(605,612)"/>
<path d="M 0,0 L 5,9 L 7,9 L 9,19 L 7,34 L 5,31 L 3,32 L 3,10 L 0,4 Z" fill="#CFB18B" transform="translate(551,317)"/>
<path d="M 0,0 L 1,12 L -1,23 L -5,24 L -5,5 Z" fill="#9E5B34" transform="translate(352,649)"/>
<path d="M 0,0 L 1,54 L -23,40 L -20,39 L 0,51 L -1,33 Z" fill="#99938C" transform="translate(489,516)"/>
<path d="M 0,0 L 2,0 L 0,4 L -31,36 L -33,36 L -31,31 Z" fill="#331207" transform="translate(476,284)"/>
<path d="M 0,0 L 2,0 L 0,4 L -38,42 L -38,39 L -1,2 Z" fill="#D29D68" transform="translate(477,271)"/>
<path d="M 0,0 L 2,2 L -31,32 L -34,32 L -28,25 L -4,4 Z" fill="#BC7C51" transform="translate(674,557)"/>
<path d="M 0,0 L 12,8 L 20,24 L 19,44 L 18,30 L 14,19 L 6,6 L 0,1 Z" fill="#838E85" transform="translate(535,303)"/>
<path d="M 0,0 L 2,1 L -28,31 L -31,31 L -29,27 L -10,10 Z" fill="#FAE3BC" transform="translate(405,242)"/>
<path d="M 0,0 L 1,43 L -16,59 L -17,57 L -1,37 Z" fill="#87867D" transform="translate(489,647)"/>
<path d="M 0,0 L 2,2 L -13,20 L -17,15 L -9,8 Z" fill="#6F4033" transform="translate(680,618)"/>
<path d="M 0,0 L 3,0 L 1,4 L -32,37 L -33,34 L -1,4 Z" fill="#300F06" transform="translate(714,543)"/>
<path d="M 0,0 L 5,4 L -12,19 L -14,17 L -7,8 Z" fill="#D8A171" transform="translate(435,221)"/>
<path d="M 0,0 L 2,0 L 3,33 L -1,29 L -1,3 Z" fill="#A46139" transform="translate(447,785)"/>
<path d="M 0,0 L 2,1 L -27,21 L -39,38 L -40,36 L -32,23 L -23,14 L -4,3 L -4,1 Z" fill="#1F303C" transform="translate(576,590)"/>
<path d="M 0,0 L 2,7 L 6,7 L 6,23 L 0,23 Z" fill="#C28358" transform="translate(459,486)"/>
<path d="M 0,0 L 3,17 L 4,53 L 2,53 L 0,34 Z" fill="#B37449" transform="translate(463,456)"/>
<path d="M 0,0 L 5,2 L 35,30 L 32,34 L 32,29 L 0,2 Z" fill="#351007" transform="translate(678,651)"/>
<path d="M 0,0 L 4,1 L 5,47 L 3,48 L 2,45 Z" fill="#C68A58" transform="translate(526,212)"/>
<path d="M 0,0 L 33,24 L 33,26 L 37,27 L 39,31 L 23,21 L 0,2 Z" fill="#B06E3F" transform="translate(210,539)"/>
<path d="M 0,0 L 40,0 L 32,2 L 51,17 L 49,18 L 28,2 L 0,1 Z" fill="#DAA16F" transform="translate(218,515)"/>
<path d="M 0,0 L 2,1 L -6,17 L -16,17 L -2,1 Z" fill="#A3674A" transform="translate(318,492)"/>
<path d="M 0,0 L 6,2 L 14,11 L 17,18 L 16,30 L 14,16 L 12,16 L 4,4 L -3,1 Z" fill="#C094F4" transform="translate(384,406)"/>
<path d="M 0,0 L 3,16 L 3,51 L 1,51 L 0,20 Z" fill="#CE9866" transform="translate(517,245)"/>
<path d="M 0,0 L 21,20 L 21,26 L 9,18 L 12,16 L 0,2 Z" fill="#B37447" transform="translate(302,557)"/>
<path d="M 0,0 L 2,0 L 1,3 L -3,7 L -36,39 L -35,35 L -6,6 Z" fill="#93522D" transform="translate(738,630)"/>
<path d="M 0,0 L 3,3 L -14,18 L -16,30 L -17,15 L -7,8 Z" fill="#E2D5C1" transform="translate(688,455)"/>
<path d="M 0,0 L 2,1 L -1,8 L -14,20 L -19,21 L -7,7 Z" fill="#CA8D65" transform="translate(296,435)"/>
<path d="M 0,0 L 2,3 L 2,25 L -1,28 L -3,27 L -2,3 Z" fill="#DFAC78" transform="translate(322,351)"/>
<path d="M 0,0 L 2,1 L -6,10 L -13,14 L -27,31 L -30,31 L -28,27 L -2,1 Z" fill="#FCE4BA" transform="translate(326,321)"/>
<path d="M 0,0 L -1,20 L -5,21 L -6,18 L -4,3 Z" fill="#99FEFE" transform="translate(491,717)"/>
<path d="M 0,0 L 0,24 L -6,19 L -6,8 L -8,7 Z" fill="#B57148" transform="translate(328,671)"/>
<path d="M 0,0 L 2,0 L 3,47 L 1,46 L -1,1 Z" fill="#BD9475" transform="translate(486,462)"/>
<path d="M 0,0 L 22,17 L 24,22 L 37,33 L 34,34 L 26,30 L 25,26 L 16,16 L 0,2 Z" fill="#914F2B" transform="translate(803,441)"/>
<path d="M 0,0 L 3,3 L -17,23 L -20,22 L -1,2 Z" fill="#E8B181" transform="translate(321,389)"/>
<path d="M 0,0 L 4,2 L 4,60 L 2,21 Z" fill="#CEB799" transform="translate(485,378)"/>
<path d="M 0,0 L 17,8 L 38,25 L 43,30 L 38,28 L 5,5 Z" fill="#AC6D3D" transform="translate(219,569)"/>
<path d="M 0,0 L 2,2 L -36,40 L -37,37 Z" fill="#EEC3A0" transform="translate(783,545)"/>
<path d="M 0,0 L 29,21 L 25,22 L 25,20 L 12,16 L 0,2 Z" fill="#833E85" transform="translate(398,513)"/>
<path d="M 0,0 L 2,2 L -9,14 L -29,30 L -9,9 Z" fill="#8D4C2A" transform="translate(723,631)"/>
<path d="M 0,0 L 6,2 L 38,29 L 34,31 L 28,26 L 28,23 L 0,1 Z" fill="#9B5A30" transform="translate(279,616)"/>
<path d="M 0,0 L 2,2 L -22,26 L -25,23 L -1,1 Z" fill="#A46742" transform="translate(825,563)"/>
<path d="M 0,0 L 2,1 L 0,5 L -24,20 L -20,13 L -8,6 Z" fill="#4FF1F2" transform="translate(631,540)"/>
<path d="M 0,0 L 2,3 L 4,30 L 0,37 L -1,10 Z" fill="#C28552" transform="translate(571,247)"/>
<path d="M 0,0 L 14,8 L 27,11 L 28,14 L 19,14 L 10,10 L 0,4 L -1,1 Z" fill="#B1B4A8" transform="translate(482,762)"/>
<path d="M 0,0 L 35,29 L 32,30 L 1,3 Z" fill="#5D301F" transform="translate(679,649)"/>
<path d="M 0,0 L 15,5 L 27,13 L 26,17 L 1,2 Z" fill="#7D489F" transform="translate(463,557)"/>
<path d="M 0,0 L 12,6 L 31,24 L 28,26 L 27,22 L 0,2 Z" fill="#985732" transform="translate(739,384)"/>
<path d="M 0,0 L 3,1 L 3,20 L -3,13 L -2,2 Z" fill="#6D3C2D" transform="translate(416,767)"/>
<path d="M 0,0 L 2,1 L -27,28 L -31,29 L -25,22 L -3,2 Z" fill="#69351E" transform="translate(343,649)"/>
<path d="M 0,0 L 9,5 L 4,4 L 1,44 Z" fill="#CF926A" transform="translate(444,594)"/>
<path d="M 0,0 L 4,1 L -28,28 L -30,27 L -4,4 Z" fill="#865746" transform="translate(601,516)"/>
<path d="M 0,0 L 24,23 L 21,23 L 2,8 Z" fill="#A57559" transform="translate(819,443)"/>
<path d="M 0,0 L 32,31 L 31,33 L 19,23 L 1,3 Z" fill="#5B301E" transform="translate(686,379)"/>
<path d="M 0,0 L 37,31 L 34,31 L 0,2 Z" fill="#A16844" transform="translate(539,476)"/>
<path d="M 0,0 L 1,5 L -1,8 L 3,5 L 1,9 L -14,20 L -6,8 L -12,14 L -14,13 L -7,6 Z" fill="#9A6355" transform="translate(334,459)"/>
<path d="M 0,0 L 2,0 L 3,38 L 5,38 L 4,40 L 0,37 Z" fill="#A28A72" transform="translate(534,653)"/>
<path d="M 0,0 L 28,24 L 8,13 L 10,10 L 0,2 Z" fill="#A77572" transform="translate(461,543)"/>
<path d="M 0,0 L 2,0 L 3,21 L -1,17 L -1,5 L -17,21 L -21,20 L -2,4 Z" fill="#AC6E6B" transform="translate(349,487)"/>
<path d="M 0,0 L 10,5 L 26,21 L 23,22 L 12,14 L 1,2 Z" fill="#976046" transform="translate(772,473)"/>
<path d="M 0,0 L 6,1 L 0,3 L 0,33 L -3,31 L -3,1 Z" fill="#AC80E7" transform="translate(378,458)"/>
<path d="M 0,0 L 2,19 L -8,30 L -13,27 L -1,15 L -1,18 L -1,7 Z" fill="#B3766E" transform="translate(326,427)"/>
<path d="M 0,0 L 2,0 L 0,4 L -19,19 L -29,30 L -32,29 L -27,23 L -13,10 L -5,6 Z" fill="#C78B67" transform="translate(327,402)"/>
<path d="M 0,0 L 2,1 L -4,18 L -5,30 L -6,20 L -9,19 L -6,9 Z" fill="#4E7274" transform="translate(615,405)"/>
<path d="M 0,0 L 21,13 L 20,17 L 3,7 L 0,3 Z" fill="#5F3826" transform="translate(446,317)"/>
<path d="M -3,3 L -3,6 L -30,31 L -34,33 L -36,31 L -6,7 L -5,4 Z" fill="#9B6A51" transform="translate(489,290)"/>
<path d="M 0,0 L 3,1 L 8,16 L 8,28 L 6,27 L 6,21 L 4,21 Z" fill="#6D92AB" transform="translate(484,626)"/>
<path d="M 0,0 L 2,1 L -3,7 L -32,34 L -34,34 L -33,31 L -9,9 Z" fill="#81411F" transform="translate(745,634)"/>
<path d="M 0,0 L 14,19 L 14,24 L 12,24 L 10,18 L 8,18 L 1,7 Z" fill="#BAD7FD" transform="translate(490,596)"/>
<path d="M 0,0 L 3,1 L -13,19 L -16,19 L -15,14 Z" fill="#CB8B58" transform="translate(211,483)"/>
<path d="M 0,0 L 0,3 L -34,38 L -37,37 L -3,3 Z" fill="#C19680" transform="translate(682,580)"/>
<path d="M 0,0 L 5,0 L -7,12 L -8,7 L -4,3 Z M -15,18 L -13,19 L -15,20 Z M -17,20 L -15,21 L -23,29 L -25,28 Z" fill="#492317" transform="translate(876,516)"/>
<path d="M 0,0 L 3,1 L 4,23 L 1,24 L -1,6 Z M 5,11 L 6,21 L 4,22 L 4,12 Z" fill="#A46D4F" transform="translate(426,313)"/>
<path d="M 0,0 L 35,29 L 33,31 L 24,21 L 21,21 L 18,16 L 0,3 Z" fill="#9C5C34" transform="translate(333,598)"/>
<path d="M 0,0 L 27,23 L 26,25 L 22,23 L 2,5 Z" fill="#8A4E2D" transform="translate(267,562)"/>
<path d="M 0,0 L 4,1 L 6,6 L 11,9 L 11,14 L 8,14 L -3,5 L -3,2 Z" fill="#B47750" transform="translate(574,452)"/>
<path d="M 0,0 L 2,0 L 1,4 L -3,9 L -16,21 L -18,21 L -17,17 Z" fill="#EFE2C1" transform="translate(368,277)"/>
<path d="M 0,0 L 17,1 L 3,2 L -17,17 L -7,5 Z" fill="#8E5B41" transform="translate(751,515)"/>
<path d="M 0,0 L 31,30 L 26,31 L 21,22 L 0,2 Z" fill="#C38F6C" transform="translate(712,478)"/>
<path d="M 0,0 L 7,8 L 8,23 L 5,28 L 3,13 L -1,4 Z" fill="#A86B86" transform="translate(410,407)"/>
<path d="M 0,0 L 1,3 L -14,18 L -26,30 L -29,29 Z" fill="#E5CFAB" transform="translate(261,385)"/>
<path d="M 0,0 L -7,14 L -27,32 L -30,31 L -4,4 Z" fill="#A36541" transform="translate(270,477)"/>
<path d="M 0,0 L 2,15 L -5,20 L -5,8 L -1,5 Z" fill="#9D5C39" transform="translate(596,780)"/>
<path d="M 0,0 L 1,22 L -4,25 L -4,7 L -2,6 Z" fill="#582D22" transform="translate(688,683)"/>
<path d="M 0,0 L 13,11 L 19,21 L 18,23 L 16,22 L 15,18 L -2,3 L 0,2 Z" fill="#BD95B8" transform="translate(467,604)"/>
<path d="M 0,0 L 3,0 L 1,4 L -16,19 L -19,18 L -2,2 Z" fill="#E9D7BD" transform="translate(652,543)"/>
<path d="M 0,0 L 10,0 L -5,15 L -6,13 Z" fill="#C0946F" transform="translate(671,515)"/>
<path d="M 0,0 L 12,5 L 11,7 L 3,3 L 0,36 Z" fill="#D6AB86" transform="translate(583,591)"/>
<path d="M 0,0 L 13,11 L 14,16 L 10,15 L 10,13 L -4,3 Z" fill="#C08761" transform="translate(543,473)"/>
<path d="M 0,0 L 4,1 L 4,3 L -12,13 L -16,13 L -14,9 Z" fill="#4E2D1D" transform="translate(605,424)"/>
<path d="M 0,0 L 3,13 L 1,33 L -1,34 L -1,1 Z" fill="#C8895F" transform="translate(466,631)"/>
<path d="M 0,0 L 13,7 L 4,12 L 1,8 Z" fill="#8E585B" transform="translate(421,581)"/>
<path d="M -3,3 L -2,6 L -8,11 L -5,17 L -12,15 L -24,23 L -5,4 Z" fill="#2F130A" transform="translate(695,368)"/>
<path d="M 0,0 L 3,1 L -14,19 L -16,27 L -21,25 L -7,7 Z" fill="#A3836F" transform="translate(484,303)"/>
<path d="M 0,0 L 1,4 L -23,28 L -25,26 L -1,2 Z" fill="#472216" transform="translate(502,257)"/>
<path d="M 0,0 L 16,15 L 16,20 L -1,3 Z" fill="#613121" transform="translate(493,862)"/>
<path d="M 0,0 L 1,45 L -2,30 L -1,6 Z" fill="#C99165" transform="translate(585,606)"/>
<path d="M 0,0 L 2,0 L 2,19 L 0,20 L -2,17 L -3,3 L -1,3 Z" fill="#8D5948" transform="translate(437,594)"/>
<path d="M 0,0 L 5,0 L 5,33 L 2,30 L 3,3 L 0,2 Z" fill="#BA9B84" transform="translate(484,516)"/>
<path d="M 0,0 L 18,17 L 13,17 L 4,10 L -1,1 Z" fill="#BE849A" transform="translate(336,455)"/>
<path d="M 0,0 L 1,52 L -4,47 L -1,45 Z" fill="#D09867" transform="translate(324,333)"/>
<path d="M 0,0 L 31,17 L 17,13 L 0,1 Z" fill="#84458E" transform="translate(443,544)"/>
<path d="M 0,0 L 2,1 L 0,5 L -18,22 L -21,21 Z" fill="#C7987E" transform="translate(301,488)"/>
<path d="M 0,0 L 2,0 L 0,4 L -24,28 L -26,27 L -10,10 Z" fill="#DDAC88" transform="translate(259,461)"/>
<path d="M 0,0 L 12,13 L 0,5 L -9,11 L -11,9 Z" fill="#AC7A5E" transform="translate(684,381)"/>
<path d="M 0,0 L 4,7 L 2,10 L 4,11 L -1,31 L -1,8 Z" fill="#AD6A42" transform="translate(463,771)"/>
<path d="M 0,0 L 2,0 L -2,17 L -2,36 L -5,34 L -5,17 L -1,1 Z" fill="#858275" transform="translate(470,706)"/>
<path d="M 0,0 L 5,33 L 3,34 L 0,21 Z" fill="#A97EF1" transform="translate(368,478)"/>
<path d="M 0,0 L 2,0 L 1,3 L -7,7 L -7,32 L -9,33 L -9,7 L -4,2 L 0,2 Z" fill="#2B3E43" transform="translate(678,463)"/>
<path d="M 0,0 L 2,4 L -14,19 L -17,18 L -1,1 Z" fill="#D09768" transform="translate(408,262)"/>
<path d="M 0,0 L 25,23 L 23,25 L 0,2 Z" fill="#502313" transform="translate(355,591)"/>
<path d="M 0,0 L 17,15 L 16,18 L -2,1 Z" fill="#C78A5E" transform="translate(691,378)"/>
<path d="M 0,0 L 2,1 L 1,5 L -10,10 L -10,12 L -16,13 L -13,9 L -15,6 L -10,6 Z" fill="#2F100B" transform="translate(394,609)"/>
<path d="M 0,0 L 4,1 L 30,28 L 26,27 L 0,1 Z" fill="#582B1E" transform="translate(354,588)"/>
<path d="M 0,0 L 2,1 L -18,14 L -26,18 L -28,17 L -17,12 L -11,3 L -2,1 Z" fill="#746A61" transform="translate(587,538)"/>
<path d="M 0,0 L 2,1 L -30,30 L -32,29 L -1,1 Z" fill="#9F6036" transform="translate(708,516)"/>
<path d="M 0,0 L 4,0 L 2,5 L -5,12 L -19,18 L -4,7 L -2,3 Z" fill="#446569" transform="translate(623,513)"/>
<path d="M 0,0 L 3,0 L 3,18 L -2,18 L -1,2 Z" fill="#804B3D" transform="translate(418,491)"/>
<path d="M 0,0 L 2,1 L 5,19 L 4,38 L 3,15 L 1,15 Z" fill="#C58C58" transform="translate(546,170)"/>
<path d="M 0,0 L 2,0 L 3,33 L 0,35 Z" fill="#9A5831" transform="translate(630,726)"/>
<path d="M 0,0 L 4,1 L 0,34 L -1,1 Z" fill="#4BEDF0" transform="translate(655,458)"/>
<path d="M 0,0 L 3,1 L 4,19 L 1,20 L -1,1 Z" fill="#6E9394" transform="translate(467,335)"/>
<path d="M 0,0 L 2,1 L 3,20 L 5,20 L 6,27 L 2,31 L 0,3 Z" fill="#BD8252" transform="translate(557,277)"/>
<path d="M 0,0 L 0,3 L -15,19 L -19,18 L -6,5 Z" fill="#C5895B" transform="translate(461,230)"/>
<path d="M 0,0 L 14,13 L 16,19 L 13,19 L -1,3 Z" fill="#A8653D" transform="translate(330,617)"/>
<path d="M 0,0 L 24,16 L 19,15 L 20,19 L 17,18 L 4,5 Z" fill="#B87749" transform="translate(287,557)"/>
<path d="M 0,0 L 9,0 L 13,4 L 11,9 L 15,13 L 3,3 Z" fill="#DBA06F" transform="translate(146,515)"/>
<path d="M 0,0 L 2,2 L -18,22 L -21,24 L -20,20 Z" fill="#DDAC87" transform="translate(283,437)"/>
<path d="M 0,0 L 1,15 L -3,26 L -6,25 L -2,9 Z" fill="#B9AEA0" transform="translate(696,427)"/>
<path d="M 0,0 L 0,3 L -19,22 L -25,26 L -23,22 L -4,3 Z" fill="#DAA77F" transform="translate(326,397)"/>
<path d="M 0,0 L 4,1 L 0,38 Z" fill="#D4D1BB" transform="translate(532,381)"/>
<path d="M 0,0 L 5,3 L 9,21 L 5,20 L 0,4 Z" fill="#A68082" transform="translate(478,619)"/>
<path d="M 0,0 L 0,8 L -5,20 L -14,30 L -20,34 L -22,34 L -21,31 L -15,29 L -9,23 L -1,1 Z" fill="#3B2346" transform="translate(414,436)"/>
<path d="M 0,0 L 0,4 L -11,6 L -21,11 L -23,10 L -18,5 L -7,1 Z" fill="#478798" transform="translate(509,297)"/>
<path d="M 0,0 L 24,14 L 23,17 L 1,3 L 0,7 Z" fill="#D3A17C" transform="translate(373,277)"/>
<path d="M 0,0 L 0,7 L -6,14 L -9,14 L -11,20 L -16,22 L -15,17 L -2,4 Z" fill="#CD9262" transform="translate(508,176)"/>
<path d="M 0,0 L 3,0 L 3,12 L 0,12 L -5,7 L -5,4 L -2,4 Z" fill="#713C25" transform="translate(319,679)"/>
<path d="M 0,0 L 2,0 L 3,6 L 3,22 L 1,25 L -2,2 Z" fill="#BF8158" transform="translate(467,663)"/>
<path d="M 0,0 L 23,19 L 20,22 L 0,1 Z" fill="#835543" transform="translate(671,647)"/>
<path d="M 0,0 L 3,1 L -14,17 L -17,15 L -3,2 Z" fill="#A5643D" transform="translate(765,613)"/>
<path d="M 0,0 L 3,1 L -11,15 L -26,29 L -28,28 Z" fill="#EABD99" transform="translate(814,514)"/>
<path d="M 0,0 L 1,27 L -1,26 L -3,42 L -3,17 L 0,18 Z" fill="#A96E4C" transform="translate(612,370)"/>
<path d="M 0,0 L 2,2 L -5,10 L -21,24 L -19,19 Z" fill="#C88F59" transform="translate(306,370)"/>
<path d="M 0,0 L 2,39 L -1,1 Z" fill="#D7A46C" transform="translate(359,291)"/>
<path d="M 0,0 L 4,1 L -6,10 L -10,19 L -14,20 L -11,11 Z" fill="#047286" transform="translate(494,704)"/>
<path d="M 0,0 L 4,1 L 2,14 L -3,22 L -3,10 Z" fill="#B9BBAD" transform="translate(535,632)"/>
<path d="M 0,0 L 13,12 L 13,14 L 3,14 L 5,12 L 0,2 Z" fill="#754333" transform="translate(775,495)"/>
<path d="M 0,0 L 2,2 L 2,14 L -3,24 L -2,6 Z" fill="#AE7F5F" transform="translate(611,395)"/>
<path d="M 0,0 L 0,4 L -21,26 L -27,31 L -26,27 L -5,5 Z" fill="#D29C64" transform="translate(297,359)"/>
<path d="M 0,0 L 1,6 L -2,9 L 0,10 L 1,8 L 1,11 L -13,13 L -1,2 Z" fill="#B18C75" transform="translate(507,285)"/>
<path d="M 0,0 L 5,3 L 7,9 L 7,23 L 4,29 L 2,29 L 4,9 L 0,2 Z" fill="#47E9EE" transform="translate(534,715)"/>
<path d="M 0,0 L 2,4 L 2,20 L -1,41 L -1,28 Z" fill="#8B5031" transform="translate(577,627)"/>
<path d="M 0,0 L 2,1 L -27,28 L -29,27 L -11,9 Z" fill="#905028" transform="translate(853,515)"/>
<path d="M 0,0 L 5,3 L 27,4 L 28,2 L 29,5 L -20,5 L -16,3 L 0,3 Z" fill="#814A35" transform="translate(855,504)"/>
<path d="M 0,0 L 1,26 L -3,31 L -1,3 Z" fill="#40DFE5" transform="translate(656,473)"/>
<path d="M 0,0 L 14,9 L 14,11 L 23,15 L 24,19 L 30,22 L 30,24 L 26,22 L 0,1 Z" fill="#9A5D37" transform="translate(691,476)"/>
<path d="M 0,0 L 2,1 L -21,22 L -26,26 L -28,25 L -23,18 L -6,5 Z" fill="#A36749" transform="translate(324,433)"/>
<path d="M 0,0 L 1,3 L 4,2 L 2,11 L -9,22 L -9,19 L -1,5 Z" fill="#452E9D" transform="translate(401,436)"/>
<path d="M 0,0 L 5,2 L 5,12 L 0,17 Z" fill="#B27A57" transform="translate(405,300)"/>
<path d="M 0,0 L 2,0 L 4,26 L 1,32 L 0,22 Z" fill="#884526" transform="translate(561,787)"/>
<path d="M 0,0 L 2,0 L 3,4 L 1,35 L 0,17 Z" fill="#9F5C34" transform="translate(613,669)"/>
<path d="M 0,0 L 5,1 L 11,7 L 11,10 L 15,12 L 13,14 L 2,3 L -5,8 L -4,3 Z" fill="#3A2216" transform="translate(688,453)"/>
<path d="M 0,0 L 19,10 L 23,13 L 22,16 L -1,1 Z" fill="#D09D7A" transform="translate(417,305)"/>
<path d="M 0,0 L 2,0 L 3,28 L -1,31 Z" fill="#884521" transform="translate(615,747)"/>
<path d="M 0,0 L 2,3 L -20,23 L -20,20 Z" fill="#E6B996" transform="translate(745,583)"/>
<path d="M 0,0 L 3,1 L -28,18 L -30,17 L -24,12 L -8,4 Z" fill="#04768A" transform="translate(597,552)"/>
<path d="M 0,0 L 18,14 L 20,19 L 0,1 Z" fill="#633424" transform="translate(290,524)"/>
<path d="M 0,0 L 2,2 L -14,18 L -18,19 L -15,14 L -5,4 Z" fill="#86513A" transform="translate(303,490)"/>
<path d="M 0,0 L 2,2 L -22,18 L -24,18 L -22,14 Z" fill="#E7C2A6" transform="translate(556,462)"/>
<path d="M 0,0 L 4,48 L 0,46 Z" fill="#31180E" transform="translate(615,359)"/>
<path d="M 0,0 L 2,25 L 0,31 L -1,1 Z" fill="#A86840" transform="translate(636,701)"/>
<path d="M 0,0 L 9,0 L -1,13 L -1,1 Z" fill="#95705F" transform="translate(535,516)"/>
<path d="M 0,0 L 2,1 L 1,6 L -3,10 L -8,11 L -14,16 L -17,15 L -5,4 Z" fill="#8C5440" transform="translate(337,493)"/>
<path d="M 0,0 L 20,17 L 20,20 L 16,19 L 0,3 Z" fill="#81482F" transform="translate(797,489)"/>
<path d="M 0,0 L 3,1 L 6,13 L 6,22 L 3,23 L 0,7 Z" fill="#BF8357" transform="translate(556,432)"/>
<path d="M 0,0 L 11,0 L 22,8 L 21,12 L 12,4 L -1,2 Z" fill="#41E8ED" transform="translate(648,411)"/>
<path d="M 0,0 L 0,28 L -2,29 L -3,15 L -1,1 Z" fill="#D49765" transform="translate(577,361)"/>
<path d="M 0,0 L 2,1 L 1,6 L -8,14 L -13,12 L -4,5 Z" fill="#AF7048" transform="translate(693,638)"/>
<path d="M 0,0 L 5,5 L 5,11 L 1,10 L 2,23 L 0,25 Z" fill="#C08972" transform="translate(462,604)"/>
<path d="M 0,0 L 2,1 L -18,20 L -22,23 L -24,21 L -6,5 Z" fill="#99572E" transform="translate(828,516)"/>
<path d="M 0,0 L 18,13 L 16,16 L 5,9 L 0,3 Z" fill="#814123" transform="translate(800,461)"/>
<path d="M 0,0 L 2,1 L 1,3 L 4,0 L 6,1 L -7,14 L -9,14 L -8,9 L -1,1 Z" fill="#CD915C" transform="translate(246,434)"/>
<path d="M 0,0 L 1,2 L -5,15 L -9,14 L -7,5 L -2,1 Z" fill="#4E8A9A" transform="translate(476,317)"/>
<path d="M 0,0 L -4,9 L -25,28 L -25,25 Z" fill="#FAEBCC" transform="translate(470,174)"/>
<path d="M 0,0 L 6,0 L -3,11 L -7,13 L -4,8 L -8,9 L -6,5 Z" fill="#6D3B2B" transform="translate(730,566)"/>
<path d="M 0,0 L 2,1 L -13,16 L -23,24 L -24,21 L -8,7 Z" fill="#CF9769" transform="translate(808,523)"/>
<path d="M 0,0 L 0,3 L -12,18 L -21,27 L -21,24 L -19,24 L -17,18 L -2,2 Z" fill="#A66744" transform="translate(290,467)"/>
<path d="M 0,0 L 2,7 L 5,2 L 2,26 L 0,27 Z" fill="#DAA26E" transform="translate(532,247)"/>
<path d="M 0,0 L 2,0 L 1,18 L -4,21 L -1,1 Z" fill="#A2AEA0" transform="translate(556,724)"/>
<path d="M 0,0 L 2,0 L 0,4 L -8,13 L -15,17 L -17,16 L -5,3 L -1,2 Z" fill="#633220" transform="translate(787,605)"/>
<path d="M 0,0 L 1,3 L -8,15 L -12,18 L -14,15 Z" fill="#3F180C" transform="translate(292,491)"/>
<path d="M 0,0 L 1,17 L -4,20 L -6,19 L -6,8 L -5,12 L -1,10 Z" fill="#A36C4F" transform="translate(602,409)"/>
<path d="M 0,0 L 2,33 L 0,34 L -1,30 L -1,19 Z" fill="#D19760" transform="translate(560,239)"/>
<path d="M 0,0 L 2,1 L -3,6 L -5,5 Z M -9,9 L -8,11 L -15,19 L -22,25 L -24,24 L -19,19 Z" fill="#CA9262" transform="translate(471,189)"/>
<path d="M 0,0 L 7,12 L 5,26 L -1,1 Z" fill="#97755F" transform="translate(467,742)"/>
<path d="M 0,0 L 4,2 L 4,15 L 1,17 L 0,10 Z" fill="#552E22" transform="translate(671,650)"/>
<path d="M 0,0 L 27,13 L 27,15 L 21,13 L 0,2 Z" fill="#6F442F" transform="translate(587,588)"/>
<path d="M 0,0 L 2,0 L 1,4 L -10,10 L -16,12 L -17,10 Z" fill="#DCCCB8" transform="translate(577,591)"/>
<path d="M 0,0 L 26,21 L 24,23 L 24,21 L 0,3 Z" fill="#8D4B28" transform="translate(843,476)"/>
<path d="M 0,0 L 10,9 L 13,9 L 23,22 L 20,22 L 0,2 Z" fill="#C08764" transform="translate(563,461)"/>
<path d="M 0,0 L 2,3 L 4,0 L 5,19 L 3,22 L 0,10 Z" fill="#7F4A35" transform="translate(669,314)"/>
<path d="M 0,0 L 2,3 L 1,23 L -3,26 L -2,18 Z" fill="#BE7F55" transform="translate(460,676)"/>
<path d="M 0,0 L 3,40 L -3,44 L -5,43 L -1,38 Z" fill="#668C93" transform="translate(490,653)"/>
<path d="M 0,0 L 13,10 L 11,13 L -1,3 Z" fill="#B07046" transform="translate(301,665)"/>
<path d="M 0,0 L 16,11 L 9,9 L 10,12 L 5,10 L -1,1 Z" fill="#A7663C" transform="translate(306,655)"/>
<path d="M 0,0 L 2,1 L -15,18 L -5,20 L -19,20 L -6,6 Z" fill="#A6673E" transform="translate(177,489)"/>
<path d="M 0,0 L 1,32 L -1,34 L -1,15 Z" fill="#5336AE" transform="translate(367,461)"/>
<path d="M 0,0 L 2,3 L 3,24 L 2,35 L 0,36 Z" fill="#07758C" transform="translate(517,384)"/>
<path d="M 0,0 L 11,0 L -18,13 L -14,6 L 0,2 Z" fill="#706760" transform="translate(639,385)"/>
<path d="M 0,0 L 2,4 L 2,21 L -11,24 L -1,19 Z" fill="#E6AF85" transform="translate(365,366)"/>
<path d="M 0,0 L 2,27 L -1,27 L -2,18 Z" fill="#7A4E3C" transform="translate(646,358)"/>
<path d="M 0,0 L 2,0 L 3,8 L 2,24 L 0,24 Z" fill="#DBA86F" transform="translate(351,298)"/>
<path d="M 0,0 L 28,23 L 0,1 Z" fill="#C1834D" transform="translate(201,524)"/>
<path d="M 0,0 L 25,22 L 22,22 L 0,2 Z" fill="#995D39" transform="translate(674,486)"/>
<path d="M 0,0 L 1,2 L -6,10 L -15,19 L -17,18 L -8,9 L -6,2 L -1,1 Z" fill="#985B3C" transform="translate(283,489)"/>
<path d="M 0,0 L 0,3 L -20,21 L -22,20 L -6,4 Z" fill="#EBB37B" transform="translate(280,416)"/>
<path d="M 0,0 L 3,1 L 2,4 L -6,7 L -4,3 Z M -8,8 L -7,10 L -9,9 Z M -14,14 L -14,17 L -20,24 L -23,23 L -16,15 Z" fill="#E3B57D" transform="translate(294,357)"/>
<path d="M 0,0 L 3,13 L 3,39 L 0,14 Z" fill="#C18452" transform="translate(573,289)"/>
<path d="M 0,0 L 2,32 L -2,28 L -1,26 Z" fill="#C49365" transform="translate(548,283)"/>
<path d="M 0,0 L 2,0 L 0,4 L -21,24 L -23,23 L -21,20 L -10,10 Z" fill="#CF9864" transform="translate(488,233)"/>
<path d="M 0,0 L 5,1 L 19,14 L 14,13 L 4,5 Z" fill="#693D35" transform="translate(392,580)"/>
<path d="M 0,0 L 2,1 L -16,18 L -18,17 L -4,2 Z M -20,18 L -18,19 L -21,19 Z" fill="#9F5C37" transform="translate(822,543)"/>
<path d="M 0,0 L 3,1 L -17,20 L -18,17 L -7,6 Z" fill="#DEAB7D" transform="translate(166,484)"/>
<path d="M 0,0 L -3,24 L -4,1 Z" fill="#BB7B93" transform="translate(396,471)"/>
<path d="M 0,0 L 4,1 L -3,12 L -5,23 L -6,14 L -2,4 Z" fill="#824286" transform="translate(334,406)"/>
<path d="M 0,0 L 16,12 L 18,16 L 15,16 L 3,4 Z" fill="#986446" transform="translate(691,384)"/>
<path d="M 0,0 L 24,22 L 0,3 Z" fill="#AD6B3E" transform="translate(273,558)"/>
<path d="M 0,0 L 11,5 L 19,13 L 17,15 L 10,7 L 1,2 Z" fill="#804A2C" transform="translate(211,513)"/>
<path d="M 0,0 L 2,1 L -7,14 L -13,14 L -7,7 Z" fill="#A56748" transform="translate(274,495)"/>
<path d="M 0,0 L 1,20 L -1,21 L -3,12 L -1,2 Z" fill="#8C574E" transform="translate(420,444)"/>
<path d="M 0,0 L 2,1 L 2,22 L -1,26 L -1,7 Z" fill="#CE966F" transform="translate(343,372)"/>
<path d="M 0,0 L 0,3 L -24,27 L -23,23 Z" fill="#EFD8B4" transform="translate(286,360)"/>
<path d="M 0,0 L 4,3 L 4,20 L 0,13 L 2,11 L -1,8 Z" fill="#B17756" transform="translate(406,353)"/>
<path d="M 0,0 L 2,0 L 2,13 L -1,13 L -4,4 Z" fill="#C07D4D" transform="translate(374,630)"/>
<path d="M 0,0 L 2,1 L -10,14 L -14,14 L -12,10 L -4,3 Z" fill="#9B5935" transform="translate(789,591)"/>
<path d="M 0,0 L 23,22 L 20,22 L 0,3 Z" fill="#D69E70" transform="translate(282,522)"/>
<path d="M 0,0 L 4,1 L 24,23 L 0,1 Z" fill="#AB6B3F" transform="translate(703,388)"/>
<path d="M 0,0 L 1,25 L -1,27 L -1,2 Z" fill="#D49569" transform="translate(606,240)"/>
<path d="M 0,0 L 3,0 L 3,2 L -19,23 L -21,22 L -5,5 Z" fill="#C08555" transform="translate(494,216)"/>
<path d="M 0,0 L 2,1 L -19,13 L -21,12 L -15,7 L -4,1 Z" fill="#467E8A" transform="translate(578,547)"/>
<path d="M 0,0 L 3,1 L -2,6 L -18,17 L -20,16 L -3,3 Z" fill="#7F6E60" transform="translate(618,516)"/>
<path d="M 0,0 L 2,0 L 2,20 L 0,28 L -3,8 L -1,8 Z" fill="#8D846F" transform="translate(628,472)"/>
<path d="M 0,0 L 2,2 L -7,13 L -12,16 L -11,10 L -5,4 Z" fill="#D3945F" transform="translate(212,487)"/>
<path d="M 0,0 L 4,1 L 22,19 L 23,23 L 0,1 Z" fill="#864F33" transform="translate(736,429)"/>
<path d="M 0,0 L 2,0 L 0,4 L -16,18 L -16,15 L -3,2 Z" fill="#B97A49" transform="translate(238,421)"/>
<path d="M 0,0 L 4,3 L 3,16 L 0,16 Z" fill="#CE9369" transform="translate(609,231)"/>
<path d="M 0,0 L 5,8 L 3,24 L -1,1 Z" fill="#789189" transform="translate(552,711)"/>
<path d="M 0,0 L 3,23 L 2,36 L 0,31 Z" fill="#A45F33" transform="translate(374,672)"/>
<path d="M 0,0 L 23,16 L 25,19 L 21,17 L 5,5 Z" fill="#A36338" transform="translate(272,592)"/>
<path d="M 0,0 L 2,2 L -19,13 L -20,16 L -23,15 L -21,15 L -22,12 L -10,5 Z" fill="#273439" transform="translate(605,574)"/>
<path d="M 0,0 L 3,1 L -12,16 L -19,17 L -14,11 L -12,14 L -2,3 Z" fill="#AF6F42" transform="translate(718,516)"/>
<path d="M 0,0 L 0,3 L -9,14 L -14,18 L -19,18 L -18,15 L -14,16 L -7,8 Z" fill="#86513A" transform="translate(310,491)"/>
<path d="M 0,0 L 15,11 L 17,16 L -1,1 Z" fill="#844225" transform="translate(815,484)"/>
<path d="M 0,0 L 2,1 L 2,13 L 0,19 L -3,18 L -1,6 Z" fill="#CD96A5" transform="translate(416,429)"/>
<path d="M 0,0 L 12,6 L 13,12 L 11,13 L 2,3 L -4,2 Z" fill="#B888F0" transform="translate(379,412)"/>
<path d="M 0,0 L 11,3 L -1,5 L -12,11 L -3,2 Z" fill="#026F81" transform="translate(644,400)"/>
<path d="M 0,0 L 10,16 L 2,12 L -1,5 Z" fill="#8EACAB" transform="translate(470,354)"/>
<path d="M 0,0 L 2,1 L -3,9 L -13,16 L -11,11 L -6,9 L -4,5 Z" fill="#57E7EF" transform="translate(537,353)"/>
<path d="M 0,0 L 0,23 L -3,25 L -7,21 L -6,17 L -1,22 L -1,1 Z" fill="#7B3D22" transform="translate(469,813)"/>
<path d="M 0,0 L 5,0 L 1,3 L 11,5 L -4,8 L -2,4 L -12,8 L -4,2 Z" fill="#77FCFC" transform="translate(504,704)"/>
<path d="M 0,0 L 2,1 L 3,9 L 0,15 L -2,3 Z" fill="#A7643A" transform="translate(587,676)"/>
<path d="M 0,0 L 2,1 L -2,6 L -20,23 L -22,22 Z" fill="#D59F74" transform="translate(783,547)"/>
<path d="M 0,0 L 5,2 L 7,6 L 19,15 L 19,17 L 15,15 L 0,2 Z" fill="#BC7B47" transform="translate(206,517)"/>
<path d="M 0,0 L 2,0 L 6,23 L 4,24 L 0,11 Z" fill="#6E908E" transform="translate(607,427)"/>
<path d="M 0,0 L 2,2 L -17,16 L -6,3 L -1,1 Z" fill="#D59A6A" transform="translate(465,225)"/>
<path d="M 0,0 L 2,3 L 1,10 L 4,11 L 0,24 Z" fill="#78422E" transform="translate(387,696)"/>
<path d="M 0,0 L 3,12 L 0,34 Z" fill="#B27550" transform="translate(576,687)"/>
<path d="M 0,0 L 2,0 L 0,4 L -12,17 L -13,15 L 0,2 Z" fill="#C18054" transform="translate(759,603)"/>
<path d="M 0,0 L 16,12 L 15,14 L 9,11 L 1,4 Z" fill="#9FA6F1" transform="translate(471,586)"/>
<path d="M -4,3 L -2,3 L -4,7 L -14,16 L -17,15 Z M -18,16 L -18,19 L -21,19 Z" fill="#D19568" transform="translate(696,529)"/>
<path d="M 0,0 L 14,14 L -1,4 Z" fill="#AB6A40" transform="translate(694,495)"/>
<path d="M 0,0 L 3,1 L 1,1 L 1,9 L -2,6 L -6,9 L -7,6 L 0,2 Z M -7,9 L -6,12 L -10,15 L -12,14 Z" fill="#B17676" transform="translate(350,472)"/>
<path d="M 0,0 L 0,3 L -17,18 L -19,18 L -18,15 L -5,3 Z" fill="#AD6E4B" transform="translate(300,439)"/>
<path d="M 0,0 L 14,2 L 13,6 L 0,3 Z" fill="#4A6165" transform="translate(655,387)"/>
<path d="M 0,0 L 1,25 L -2,22 L -1,1 Z" fill="#C8915F" transform="translate(309,342)"/>
<path d="M 0,0 L 1,3 L 6,4 L -10,11 L -8,7 L 0,2 Z" fill="#4A2619" transform="translate(721,343)"/>
<path d="M 0,0 L 2,1 L 2,18 L 0,25 L -2,24 L -1,15 Z" fill="#CB9367" transform="translate(585,267)"/>
<path d="M 0,0 L 2,0 L 1,22 L -1,22 L -1,4 Z" fill="#B26E45" transform="translate(451,797)"/>
<path d="M 0,0 L -1,5 L -14,7 L -14,3 Z" fill="#D1C4AF" transform="translate(528,770)"/>
<path d="M 0,0 L 3,1 L -7,6 L -17,2 L -3,1 Z" fill="#017489" transform="translate(521,758)"/>
<path d="M 0,0 L 3,13 L 10,22 L 5,21 L 0,14 L -1,7 Z" fill="#39E1E6" transform="translate(492,726)"/>
<path d="M 0,0 L 2,1 L -11,11 L -14,12 L -13,8 L -6,2 L -1,1 Z" fill="#ECD8C3" transform="translate(565,600)"/>
<path d="M 0,0 L 0,3 L -21,16 L -23,15 L -19,11 L -11,7 Z" fill="#82756E" transform="translate(560,552)"/>
<path d="M 0,0 L 2,1 L 2,24 L 0,23 L -1,1 Z" fill="#528B93" transform="translate(631,470)"/>
<path d="M 0,0 L 0,3 L -17,22 L -20,21 L -14,14 Z" fill="#C28651" transform="translate(281,397)"/>
<path d="M 0,0 L 12,0 L 12,2 L 27,11 L 14,5 L 0,2 Z" fill="#BD7F8C" transform="translate(373,384)"/>
<path d="M 0,0 L 1,10 L -1,15 L -4,15 L -5,12 L -1,2 Z" fill="#E0CFB4" transform="translate(556,346)"/>
<path d="M 0,0 L 2,0 L 6,10 L 5,30 L 0,2 Z" fill="#95A09B" transform="translate(549,317)"/>
<path d="M 0,0 L 1,7 L -10,19 L -13,18 L -2,7 Z" fill="#CC9365" transform="translate(508,156)"/>
<path d="M 0,0 L 2,0 L 2,9 L -1,11 L -2,8 L -5,10 L -4,1 L -1,3 Z" fill="#965536" transform="translate(556,826)"/>
<path d="M 0,0 L 5,1 L 4,10 L 0,14 Z" fill="#734331" transform="translate(681,660)"/>
<path d="M 0,0 L 5,1 L 4,3 L -7,8 L -9,4 Z" fill="#3C1F30" transform="translate(436,588)"/>
<path d="M 0,0 L 10,6 L 14,10 L 13,13 L -2,1 Z" fill="#B06F42" transform="translate(319,587)"/>
<path d="M 0,0 L 19,19 L 1,3 Z" fill="#AF6F43" transform="translate(302,557)"/>
<path d="M 0,0 L 6,0 L 10,5 L 24,12 L 22,13 L 0,1 Z" fill="#C5868C" transform="translate(429,535)"/>
<path d="M 0,0 L 2,1 L -3,11 L -3,27 L -5,27 L -6,23 L -6,12 L -2,2 Z" fill="#048190" transform="translate(627,414)"/>
<path d="M 0,0 L 3,5 L 3,20 L 1,17 L -1,18 Z" fill="#CBC0A7" transform="translate(555,331)"/>
<path d="M 0,0 L 0,3 L -10,13 L -21,22 L -14,13 Z" fill="#DBA670" transform="translate(452,286)"/>
<path d="M 0,0 L 2,3 L 1,21 L -1,22 L -1,5 Z" fill="#7C3C23" transform="translate(534,837)"/>
<path d="M 0,0 L 0,7 L 2,8 L 0,16 L -3,14 L -4,2 Z" fill="#C58250" transform="translate(335,665)"/>
<path d="M 0,0 L 2,20 L 5,17 L 5,23 L 0,26 Z" fill="#38CFE0" transform="translate(516,592)"/>
<path d="M 0,0 L 13,9 L 20,17 L 19,19 L 2,3 Z" fill="#AE6E42" transform="translate(301,546)"/>
<path d="M 0,0 L 21,0 L 13,3 L 6,9 L 10,2 L 1,2 Z" fill="#D09768" transform="translate(699,515)"/>
<path d="M 0,0 L 18,18 L 10,15 L 9,11 L 2,5 Z" fill="#A6704C" transform="translate(675,476)"/>
<path d="M 0,0 L 0,3 L -12,17 L -15,16 L -14,14 L -4,3 Z" fill="#8E5642" transform="translate(331,469)"/>
<path d="M 0,0 L 12,10 L 12,13 L 8,11 L 0,3 Z" fill="#A8663B" transform="translate(721,367)"/>
<path d="M 0,0 L 2,2 L -8,13 L -14,17 L -3,3 Z" fill="#D79C6C" transform="translate(459,248)"/>
<path d="M 0,0 L 3,18 L -1,19 L -1,2 Z" fill="#592C21" transform="translate(392,684)"/>
<path d="M 0,0 L 2,1 L -1,2 L -3,8 L -5,6 L -16,20 L -17,18 L -14,13 L -5,3 Z" fill="#426F71" transform="translate(488,691)"/>
<path d="M 0,0 L 24,13 L 23,15 L 3,3 Z" fill="#B37E9A" transform="translate(466,555)"/>
<path d="M 0,0 L 12,9 L 10,11 L 6,10 L 1,6 L 2,3 L 0,2 Z" fill="#C18253" transform="translate(293,536)"/>
<path d="M 0,0 L 2,1 L -17,20 L -20,21 L -20,19 L -4,3 Z" fill="#9C5A32" transform="translate(864,516)"/>
<path d="M 0,0 L 3,12 L 2,21 L -1,21 Z" fill="#854E40" transform="translate(408,488)"/>
<path d="M 0,0 L 6,5 L 5,9 L -1,3 L -7,8 L -10,8 L -10,6 Z M -12,8 L -10,9 L -14,10 Z" fill="#C6926D" transform="translate(558,463)"/>
<path d="M 0,0 L 14,11 L 13,14 L 9,13 L 6,7 L 0,3 Z" fill="#9DB1AD" transform="translate(617,458)"/>
<path d="M 0,0 L 0,3 L -19,22 L -21,21 L -12,11 Z" fill="#D39B64" transform="translate(320,389)"/>
<path d="M 0,0 L 5,2 L 11,10 L -2,3 Z" fill="#577277" transform="translate(672,391)"/>
<path d="M 0,0 L 2,1 L -4,12 L -4,28 L -7,25 L -4,3 Z" fill="#0C798E" transform="translate(488,323)"/>
<path d="M 0,0 L 3,23 L 0,19 L -1,5 Z" fill="#609094" transform="translate(468,726)"/>
<path d="M 0,0 L 2,0 L 3,6 L 3,16 L 0,18 Z" fill="#ABBDB3" transform="translate(531,674)"/>
<path d="M 0,0 L 3,1 L -9,13 L -12,11 Z" fill="#DDAC88" transform="translate(356,642)"/>
<path d="M 0,0 L 4,0 L 5,16 L 2,14 L 1,2 L -1,1 Z" fill="#8E5943" transform="translate(421,602)"/>
<path d="M 0,0 L 2,1 L -15,18 L -17,18 L -15,14 L -5,3 Z" fill="#A2633B" transform="translate(665,555)"/>
<path d="M 0,0 L 13,12 L 12,14 L 4,10 L 2,3 L 0,3 Z" fill="#9F6240" transform="translate(578,495)"/>
<path d="M 0,0 L 13,10 L 12,12 L 6,10 L 1,2 Z" fill="#B07149" transform="translate(575,469)"/>
<path d="M 0,0 L 2,4 L -7,12 L -9,10 L -2,2 Z" fill="#D7A071" transform="translate(421,285)"/>
<path d="M 0,0 L 15,13 L 14,15 L 7,7 L 2,5 L 1,7 Z" fill="#996D5A" transform="translate(629,252)"/>
<path d="M 0,0 L 21,18 L 18,18 L 2,5 Z" fill="#865B4B" transform="translate(649,627)"/>
<path d="M 0,0 L 1,3 L -4,6 L -2,2 Z M -9,9 L -7,10 L -13,17 L -19,19 L -20,17 L -11,11 Z" fill="#037E8D" transform="translate(642,533)"/>
<path d="M 0,0 L 4,1 L 6,5 L 21,16 L 18,16 L 0,2 Z" fill="#A76838" transform="translate(181,516)"/>
<path d="M 0,0 L 18,0 L 4,2 L 3,12 L 1,12 Z" fill="#BBACA1" transform="translate(531,515)"/>
<path d="M 0,0 L 2,0 L 0,4 L -16,20 L -18,19 L -4,5 Z" fill="#AD6E49" transform="translate(296,432)"/>
<path d="M 0,0 L 1,26 L -1,23 L -3,24 L -3,16 L -1,17 Z" fill="#794835" transform="translate(629,337)"/>
<path d="M 0,0 L 2,3 L -11,16 L -14,16 L -7,8 Z" fill="#C2895C" transform="translate(416,273)"/>
<path d="M 0,0 L 3,0 L 3,2 L -9,14 L -11,9 L -2,4 Z" fill="#E5AD7B" transform="translate(442,253)"/>
<path d="M 0,0 L 2,1 L 2,27 L -1,9 Z" fill="#4E271E" transform="translate(671,688)"/>
<path d="M 0,0 L 16,13 L 16,15 L 11,14 L 0,2 Z" fill="#855543" transform="translate(694,667)"/>
<path d="M 0,0 L 7,3 L 17,14 L 2,3 Z" fill="#A5643B" transform="translate(348,600)"/>
<path d="M 0,0 L 14,11 L 17,16 L 0,1 Z" fill="#D6996B" transform="translate(212,579)"/>
<path d="M 0,0 L 5,3 L 7,1 L 7,10 L -1,5 Z" fill="#B78B7F" transform="translate(482,556)"/>
<path d="M 0,0 L 9,6 L 9,19 L 7,24 L 4,23 L 6,23 L 7,8 L 0,1 Z" fill="#9D816B" transform="translate(619,485)"/>
<path d="M 0,0 L -6,11 L -10,13 L -14,13 L -14,11 L -4,4 Z" fill="#E6BFC7" transform="translate(406,459)"/>
<path d="M 0,0 L 3,1 L -10,14 L -13,13 Z" fill="#603225" transform="translate(330,453)"/>
<path d="M 0,0 L 3,1 L -12,15 L -14,13 L -6,4 L -2,3 Z" fill="#B07243" transform="translate(260,439)"/>
<path d="M 0,0 L 5,1 L 10,6 L 9,8 L 7,5 L 3,6 L 0,3 L -2,5 L -4,3 Z" fill="#B38564" transform="translate(724,350)"/>
<path d="M 0,0 L 3,16 L 0,29 Z" fill="#653A2D" transform="translate(439,688)"/>
<path d="M 0,0 L 4,1 L 15,12 L 14,15 L 0,1 Z" fill="#824324" transform="translate(783,458)"/>
<path d="M 0,0 L 11,0 L 13,2 L -4,5 Z" fill="#FAE3FE" transform="translate(364,407)"/>
<path d="M 0,0 L 2,0 L 2,20 L 0,18 L -1,1 Z" fill="#9F6652" transform="translate(406,381)"/>
<path d="M 0,0 L 2,2 L -9,14 L -12,12 Z" fill="#92522C" transform="translate(723,631)"/>
<path d="M 0,0 L 0,3 L -7,10 L -13,13 L -11,9 Z" fill="#B17142" transform="translate(687,556)"/>
<path d="M 0,0 L 16,14 L 13,14 L -1,1 Z" fill="#D39660" transform="translate(210,517)"/>
<path d="M 0,0 L 7,3 L 12,9 L 8,11 L 4,4 L 0,2 Z" fill="#7A442E" transform="translate(784,487)"/>
<path d="M 0,0 L 2,2 L -2,7 L -11,13 L -11,10 Z" fill="#D89C69" transform="translate(250,445)"/>
<path d="M 0,0 L 2,0 L 1,23 L -1,18 L -1,1 Z" fill="#AE734F" transform="translate(390,344)"/>
<path d="M 0,0 L 2,3 L 3,19 L 0,22 L 0,11 Z" fill="#F0C592" transform="translate(515,200)"/>
<path d="M 0,0 L 4,1 L 2,4 L -11,4 L -12,1 L -2,1 Z" fill="#9EFFFE" transform="translate(517,752)"/>
<path d="M 0,0 L 1,4 L -7,20 L -9,20 L -4,10 Z" fill="#162B34" transform="translate(552,739)"/>
<path d="M 0,0 L 15,11 L 17,17 L 5,4 L -1,2 Z" fill="#576C66" transform="translate(534,690)"/>
<path d="M 0,0 L 2,3 L -7,12 L -10,12 L -10,9 L -2,2 Z" fill="#DCA983" transform="translate(324,671)"/>
<path d="M 0,0 L 1,12 L -3,12 L -2,2 Z" fill="#AD6B41" transform="translate(352,649)"/>
<path d="M 0,0 L 14,10 L 14,13 L 10,11 L 0,1 Z" fill="#C6855B" transform="translate(247,614)"/>
<path d="M 0,0 L 2,2 L -10,13 L -13,12 L -4,4 Z" fill="#B47349" transform="translate(674,557)"/>
<path d="M 0,0 L 13,13 L 10,13 L -1,2 Z" fill="#6B3828" transform="translate(325,557)"/>
<path d="M 0,0 L 4,1 L -11,16 L -14,15 L -1,2 Z" fill="#794F40" transform="translate(562,516)"/>
<path d="M 0,0 L 2,0 L 2,17 L 0,17 L 0,8 L -2,7 Z" fill="#BF7F51" transform="translate(457,459)"/>
<path d="M 0,0 L 6,8 L 5,11 L 11,15 L 10,17 L 4,12 L 0,5 Z" fill="#939E95" transform="translate(612,450)"/>
<path d="M 0,0 L 2,1 L 4,17 L 0,15 Z" fill="#50ECF1" transform="translate(623,425)"/>
<path d="M 0,0 L 9,8 L 5,10 L 0,2 Z" fill="#B16F45" transform="translate(756,421)"/>
<path d="M 0,0 L 1,9 L 3,10 L -4,15 L -5,12 L -2,12 L -2,4 Z" fill="#AC7557" transform="translate(595,419)"/>
<path d="M 0,0 L 9,9 L 2,7 L 0,18 Z" fill="#996A52" transform="translate(620,242)"/>
<path d="M 0,0 L 2,0 L 3,7 L 2,14 L -1,15 Z" fill="#A67A61" transform="translate(547,621)"/>
<path d="M 0,0 L 13,6 L 10,13 L 9,8 L 0,2 Z" fill="#C3956F" transform="translate(595,596)"/>
<path d="M -3,2 L 0,3 L -5,8 L -11,13 L -13,9 L -8,7 Z" fill="#82418F" transform="translate(349,394)"/>
<path d="M 0,0 L 1,11 L -4,10 L -5,5 L -2,4 Z" fill="#CEA27A" transform="translate(547,371)"/>
<path d="M 0,0 L -6,11 L -14,13 L -1,1 Z" fill="#E4E4DA" transform="translate(546,368)"/>
<path d="M 0,0 L 3,0 L 0,20 Z" fill="#834124" transform="translate(575,757)"/>
<path d="M -3,2 L -1,3 L 0,11 L -4,15 L -5,4 Z" fill="#C68350" transform="translate(365,638)"/>
<path d="M 0,0 L 11,10 L 7,10 L -1,2 Z" fill="#794028" transform="translate(340,633)"/>
<path d="M 0,0 L 5,1 L 3,14 L 1,6 L -1,7 Z" fill="#A58068" transform="translate(537,636)"/>
<path d="M 0,0 L 5,11 L 5,14 L 2,15 L 0,8 Z" fill="#88D1F7" transform="translate(501,618)"/>
<path d="M 0,0 L -1,30 L -2,3 Z" fill="#704641" transform="translate(441,590)"/>
<path d="M 0,0 L 6,2 L 11,7 L 10,9 L -2,2 Z" fill="#9A92F0" transform="translate(461,581)"/>
<path d="M 0,0 L 4,0 L 16,13 L 14,15 L 0,1 Z" fill="#B57646" transform="translate(259,516)"/>
<path d="M 0,0 L 3,1 L 6,9 L 6,13 L 3,12 Z" fill="#8D5083" transform="translate(392,497)"/>
<path d="M 0,0 L 19,14 L 16,14 L 3,4 Z" fill="#894825" transform="translate(792,476)"/>
<path d="M 0,0 L 2,3 L 0,7 L -8,15 L -10,13 L -2,5 Z" fill="#3B1922" transform="translate(334,449)"/>
<path d="M 0,0 L 2,0 L 0,4 L -14,12 L -14,9 Z" fill="#6C3C24" transform="translate(578,442)"/>
<path d="M 0,0 L 2,1 L -10,12 L -10,9 L -5,4 Z" fill="#AE7FEC" transform="translate(359,406)"/>
<path d="M 0,0 L -4,9 L -12,14 L -4,4 Z" fill="#CB8E59" transform="translate(266,402)"/>
<path d="M 0,0 L 13,12 L 10,12 L -1,3 Z" fill="#9F684C" transform="translate(700,400)"/>
<path d="M 0,0 L 2,0 L 0,4 L -15,17 L -13,13 Z" fill="#F2C3A1" transform="translate(325,395)"/>
<path d="M 0,0 L 12,10 L -1,3 Z" fill="#A96640" transform="translate(756,398)"/>
<path d="M 0,0 L 9,0 L 13,1 L 13,3 L -5,4 L -3,1 Z" fill="#B1FFFF" transform="translate(507,317)"/>
<path d="M 0,0 L 3,1 L 4,21 Z" fill="#84849A" transform="translate(484,626)"/>
<path d="M 0,0 L 11,8 L 9,12 L 7,7 L 5,7 Z" fill="#5A2D1F" transform="translate(314,548)"/>
<path d="M 0,0 L 2,1 L -14,16 L -16,15 L -1,1 Z" fill="#B67645" transform="translate(724,525)"/>
<path d="M 0,0 L 4,0 L 4,3 L -24,1 Z" fill="#E6CFB3" transform="translate(487,513)"/>
<path d="M 0,0 L 0,6 L -6,11 L -10,12 L -11,10 L -2,1 Z" fill="#B98DF2" transform="translate(392,439)"/>
<path d="M 0,0 L 2,1 L -7,11 L -12,13 L -1,1 Z" fill="#F3C992" transform="translate(271,378)"/>
<path d="M 0,0 L 1,11 L -1,14 L -2,1 Z" fill="#C68A5B" transform="translate(539,249)"/>
<path d="M 0,0 L 2,1 L -10,13 L -11,10 L -6,4 Z" fill="#4C261C" transform="translate(776,618)"/>
<path d="M 0,0 L 10,1 L 4,1 L 2,7 L -2,7 Z" fill="#E0CFBA" transform="translate(667,514)"/>
<path d="M 0,0 L 1,3 L -12,15 L -13,13 L -8,8 Z" fill="#C78956" transform="translate(212,475)"/>
<path d="M 0,0 L 3,3 L -6,12 L -8,11 L -1,1 Z" fill="#ECDBC4" transform="translate(688,455)"/>
<path d="M 0,0 L 3,17 L 1,17 L 2,21 L 0,21 Z" fill="#C28452" transform="translate(455,419)"/>
<path d="M 0,0 L 2,2 L 1,12 L -2,16 L -2,3 Z" fill="#B7774A" transform="translate(569,418)"/>
<path d="M 0,0 L 3,1 L -4,8 L -8,12 L -11,11 Z" fill="#DBC4A1" transform="translate(243,403)"/>
<path d="M 0,0 L 5,1 L 13,9 L -1,1 Z" fill="#A37055" transform="translate(680,387)"/>
<path d="M 0,0 L 9,0 L 13,5 L 0,3 Z" fill="#73337D" transform="translate(372,387)"/>
<path d="M 0,0 L 3,3 L 1,18 L -1,18 L -1,3 Z" fill="#924F2E" transform="translate(541,829)"/>
<path d="M 0,0 L 2,2 L -10,13 L -13,11 L -7,8 L -7,6 Z" fill="#9B5C39" transform="translate(629,591)"/>
<path d="M 0,0 L 2,1 L -3,6 L -9,8 L -11,6 Z" fill="#5CF5F7" transform="translate(586,567)"/>
<path d="M 0,0 L -3,8 L -6,11 L -10,10 Z" fill="#DAB391" transform="translate(149,498)"/>
<path d="M 0,0 L 1,13 L -2,23 L -2,12 Z" fill="#D2C1AB" transform="translate(673,473)"/>
<path d="M 0,0 L 14,10 L 12,12 L 0,2 Z" fill="#975B39" transform="translate(571,455)"/>
<path d="M 0,0 L 2,0 L 0,4 L -9,12 L -11,11 L -6,6 Z M -12,12 L -11,14 L -13,13 Z" fill="#AC7050" transform="translate(315,422)"/>
<path d="M 0,0 L 6,7 L 2,5 L 1,21 Z" fill="#9B7D69" transform="translate(696,418)"/>
<path d="M 0,0 L 11,2 L -6,6 L -4,1 Z" fill="#C89CF6" transform="translate(365,404)"/>
<path d="M 0,0 L 6,5 L 4,8 L -3,2 Z" fill="#9E7A65" transform="translate(678,389)"/>
<path d="M 0,0 L 1,11 L -1,12 L -3,2 Z" fill="#E4AE7B" transform="translate(358,371)"/>
<path d="M 0,0 L 2,1 L -9,11 L -13,12 L -8,6 Z" fill="#532A1D" transform="translate(708,355)"/>
<path d="M 0,0 L 17,3 L 17,5 L 0,2 Z" fill="#67939D" transform="translate(513,298)"/>
<path d="M 0,0 L 4,1 L 1,22 Z" fill="#D39C66" transform="translate(526,212)"/>
<path d="M 0,0 L 3,2 L 3,8 L -1,11 L -2,6 Z" fill="#9B583A" transform="translate(528,854)"/>
<path d="M 0,0 L 14,0 L 15,3 L 0,1 Z" fill="#BAAF9E" transform="translate(495,773)"/>
<path d="M 0,0 L 2,0 L 3,16 L -1,15 L 0,5 Z" fill="#8B4A26" transform="translate(348,689)"/>
<path d="M 0,0 L 1,23 L -2,22 L -1,15 Z" fill="#9F6C51" transform="translate(476,667)"/>
<path d="M 0,0 L 1,16 L -2,24 L -1,12 Z" fill="#9D6042" transform="translate(578,647)"/>
<path d="M 0,0 L 2,2 L -1,7 L -7,11 L -7,6 L 0,2 Z" fill="#471F13" transform="translate(380,617)"/>
<path d="M 0,0 L 9,5 L 4,4 L 0,8 Z" fill="#C58D77" transform="translate(444,594)"/>
<path d="M 0,0 L 16,10 L 16,12 L 11,10 L 4,4 Z" fill="#AB6A3D" transform="translate(251,583)"/>
<path d="M 0,0 L 0,3 L -12,14 L -14,13 L -10,8 Z" fill="#BD7C50" transform="translate(822,529)"/>
<path d="M 0,0 L 4,0 L 17,12 L 14,12 L 0,1 Z" fill="#BB7B48" transform="translate(249,516)"/>
<path d="M 0,0 L 4,1 L 1,3 L 0,16 L -1,1 Z" fill="#5DF6F6" transform="translate(655,458)"/>
<path d="M -2,0 L 5,2 L 5,4 L -10,6 L -6,2 Z" fill="#086F88" transform="translate(511,309)"/>
<path d="M 0,0 L 2,3 L -2,8 L -7,11 L -3,3 Z" fill="#603222" transform="translate(520,872)"/>
<path d="M 0,0 L 11,7 L -4,2 Z" fill="#D4A37A" transform="translate(628,613)"/>
<path d="M 0,0 L 3,0 L 3,10 L 0,13 Z" fill="#B07359" transform="translate(452,599)"/>
<path d="M 0,0 L 12,6 L 12,8 L 6,7 L 0,3 Z" fill="#A287F2" transform="translate(451,567)"/>
<path d="M 0,0 L 16,13 L 13,13 L 3,4 Z" fill="#9A5B33" transform="translate(287,557)"/>
<path d="M 0,0 L 2,1 L -1,1 Z M -5,5 L -4,8 L -6,10 L -14,15 L -12,10 L -8,8 Z" fill="#C4956E" transform="translate(675,522)"/>
<path d="M 0,0 L 1,3 L -2,7 L -14,7 L -3,5 L -1,1 Z" fill="#6F3C24" transform="translate(211,504)"/>
<path d="M 0,0 L 2,0 L -1,5 L 14,6 L -3,7 L -3,3 L 0,2 Z" fill="#B87A51" transform="translate(194,502)"/>
<path d="M 0,0 L 3,0 L 0,5 L 7,7 L -8,7 L -3,6 L -1,2 Z" fill="#955D52" transform="translate(344,502)"/>
<path d="M 0,0 L 9,8 L 4,8 L 1,5 Z" fill="#BD8662" transform="translate(734,501)"/>
<path d="M 0,0 L 15,12 L 12,12 L 0,2 Z" fill="#985D3A" transform="translate(561,495)"/>
<path d="M 0,0 L 14,13 L 0,3 Z" fill="#A26541" transform="translate(556,475)"/>
<path d="M 0,0 L 0,3 L -9,12 L -15,11 L -3,3 Z" fill="#CA9EF4" transform="translate(394,447)"/>
<path d="M 0,0 L -1,15 L -3,6 Z" fill="#E9B47E" transform="translate(448,368)"/>
<path d="M 0,0 L 4,5 L 4,16 L -1,1 Z" fill="#6AF4F7" transform="translate(530,331)"/>
<path d="M 0,0 L 11,1 L -7,5 L -6,2 Z" fill="#4DDBE5" transform="translate(506,313)"/>
<path d="M 0,0 L 2,2 L -8,12 L -10,12 L -10,9 L -6,8 L -6,5 L -3,4 Z" fill="#CA9464" transform="translate(446,225)"/>
<path d="M 0,0 L 1,2 L -12,14 L -14,14 L -12,10 L -4,3 Z" fill="#D19A66" transform="translate(504,219)"/>
<path d="M 0,0 L 2,1 L 4,12 L 1,15 Z" fill="#D39A64" transform="translate(546,170)"/>
<path d="M 0,0 L 4,1 L 3,5 L -2,8 L -1,1 Z" fill="#9E5E3D" transform="translate(610,775)"/>
<path d="M 0,0 L 2,18 L -1,20 L -1,9 Z" fill="#904E2B" transform="translate(623,750)"/>
<path d="M 0,0 L 1,12 L -3,12 L -1,1 Z" fill="#653627" transform="translate(422,753)"/>
<path d="M 0,0 L 3,2 L 6,10 L 6,18 L 2,5 L 0,5 Z" fill="#998369" transform="translate(553,709)"/>
<path d="M 0,0 L 2,2 L -9,12 L -11,12 L -10,9 L -2,2 Z" fill="#8A4925" transform="translate(722,656)"/>
<path d="M -2,2 L -3,7 L -13,16 L -11,12 Z" fill="#965530" transform="translate(714,630)"/>
<path d="M 0,0 L 16,13 L 1,3 Z" fill="#B27242" transform="translate(231,567)"/>
<path d="M 0,0 L 2,1 L -7,8 L -10,7 L -5,1 Z" fill="#8C533C" transform="translate(740,556)"/>
<path d="M 0,0 L 8,6 L 5,8 L 6,10 L 2,8 L 2,5 Z" fill="#B77946" transform="translate(202,533)"/>
<path d="M 0,0 L 2,1 L -6,9 L -10,10 L -11,8 L -8,5 L -8,7 Z" fill="#A26E56" transform="translate(591,516)"/>
<path d="M 0,0 L 12,10 L 9,10 L -1,1 Z" fill="#4F2112" transform="translate(801,496)"/>
<path d="M 0,0 L 2,2 L -8,12 L -10,11 L -5,6 Z" fill="#A678EA" transform="translate(395,447)"/>
<path d="M 0,0 L 4,2 L 0,7 L -5,4 L -4,2 Z" fill="#AA6E50" transform="translate(318,450)"/>
<path d="M 0,0 L 1,3 L 4,2 L 3,6 L -4,13 L -2,7 Z" fill="#5739AB" transform="translate(401,436)"/>
<path d="M 0,0 L 2,1 L -5,18 L -7,17 L -5,10 Z" fill="#C3858F" transform="translate(332,407)"/>
<path d="M -1,1 L -3,6 L -10,9 L -12,8 L -7,3 Z" fill="#E8D4AD" transform="translate(336,313)"/>
<path d="M 0,0 L 2,0 L 1,5 L -2,8 L -6,8 L 0,2 Z" fill="#C88B5D" transform="translate(507,202)"/>
<path d="M 0,0 L 2,0 L 2,8 L 0,10 L -3,9 L -3,4 L -1,5 Z" fill="#7C3E25" transform="translate(481,842)"/>
<path d="M 0,0 L 2,0 L 0,4 L -7,10 L -5,3 Z" fill="#542D21" transform="translate(589,804)"/>
<path d="M 0,0 L 3,19 L 1,21 L 0,18 Z" fill="#874B2C" transform="translate(567,692)"/>
<path d="M 0,0 L 6,0 L 10,5 L 6,6 L 0,1 Z" fill="#A9673C" transform="translate(307,641)"/>
<path d="M 0,0 L 12,6 L 12,9 L 9,9 L 0,1 Z" fill="#A26037" transform="translate(247,612)"/>
<path d="M 0,0 L 2,1 L -11,14 L -14,12 L -8,8 Z" fill="#B16F43" transform="translate(649,600)"/>
<path d="M 0,0 L 2,1 L -8,12 L -10,10 Z" fill="#A3623C" transform="translate(781,579)"/>
<path d="M 0,0 L 15,11 L 13,12 L 0,2 Z" fill="#A86F56" transform="translate(461,543)"/>
<path d="M 0,0 L 15,10 L 15,12 L 11,10 L 1,2 Z" fill="#DD9F69" transform="translate(215,534)"/>
<path d="M 0,0 L 0,14 L -3,14 L -2,5 Z" fill="#CFBEA8" transform="translate(672,496)"/>
<path d="M -1,1 L 1,18 L -3,11 Z" fill="#C48456" transform="translate(460,475)"/>
<path d="M 0,0 L 12,10 L 10,12 L 0,3 Z" fill="#BD865D" transform="translate(700,468)"/>
<path d="M 0,0 L 10,5 L 9,8 L 0,2 Z" fill="#39E1E7" transform="translate(632,452)"/>
<path d="M 0,0 L 2,2 L 1,11 L -1,13 L -2,5 Z" fill="#C28354" transform="translate(457,440)"/>
<path d="M 0,0 L 2,2 L 2,10 L -1,11 L -1,1 Z" fill="#B77E5B" transform="translate(611,395)"/>
<path d="M 0,0 L 1,4 L -3,13 L -5,11 L -2,2 Z" fill="#627F81" transform="translate(472,319)"/>
<path d="M 0,0 L 13,7 L 6,6 L -1,1 Z" fill="#C59271" transform="translate(417,305)"/>
<path d="M 0,0 L 2,12 L -1,14 L -1,1 Z" fill="#A16A4B" transform="translate(406,303)"/>
<path d="M 0,0 L 12,7 L 10,9 L 0,2 Z" fill="#7D4A2D" transform="translate(391,283)"/>
<path d="M 0,0 L 9,9 L 7,11 L -1,2 Z" fill="#9F99F3" transform="translate(488,591)"/>
<path d="M 0,0 L 13,5 L 14,8 L 0,2 Z" fill="#7A5643" transform="translate(587,588)"/>
<path d="M 0,0 L 11,7 L 10,10 L -1,1 Z" fill="#B07046" transform="translate(284,553)"/>
<path d="M 0,0 L 11,9 L 6,9 L 0,2 Z" fill="#B48365" transform="translate(595,500)"/>
<path d="M 0,0 L 2,11 L -3,10 L -1,1 Z" fill="#895091" transform="translate(354,499)"/>
<path d="M 0,0 L 1,3 L -3,8 L -9,9 Z" fill="#5E2F1D" transform="translate(292,491)"/>
<path d="M 0,0 L 8,6 L 8,9 L 0,4 Z" fill="#C58E6A" transform="translate(579,484)"/>
<path d="M 0,0 L 13,13 L 9,13 L 0,2 Z" fill="#8E614C" transform="translate(863,487)"/>
<path d="M -2,2 L -1,5 L -7,13 L -10,10 L -5,5 Z" fill="#A76844" transform="translate(264,474)"/>
<path d="M 0,0 L 0,3 L -9,10 L -11,9 Z M -12,10 L -14,14 Z" fill="#AB6C47" transform="translate(280,457)"/>
<path d="M 0,0 L 6,3 L 13,12 L 0,2 Z" fill="#9A5933" transform="translate(821,449)"/>
<path d="M 0,0 L 2,1 L -9,9 L -12,8 L -7,4 Z" fill="#7B4F38" transform="translate(562,453)"/>
<path d="M 0,0 L 6,1 L 10,5 L 9,8 L 0,1 Z" fill="#A46946" transform="translate(587,444)"/>
<path d="M 0,0 L 11,9 L 10,12 L 0,2 Z" fill="#935C3F" transform="translate(718,410)"/>
<path d="M 0,0 L 1,2 L -3,10 L -8,12 L -3,3 Z" fill="#C48C78" transform="translate(332,405)"/>
<path d="M 0,0 L 0,3 L -9,11 L -11,9 Z" fill="#E3C4AA" transform="translate(684,381)"/>
<path d="M 0,0 L 2,2 L -2,11 L -3,4 Z" fill="#9D634C" transform="translate(643,274)"/>
<path d="M 0,0 L 8,4 L 8,7 L 0,4 Z" fill="#8B9388" transform="translate(474,756)"/>
<path d="M 0,0 L 1,13 L -2,15 L -1,5 Z" fill="#9C582F" transform="translate(608,698)"/>
<path d="M 0,0 L 2,0 L 8,10 L 7,12 L 5,11 L 4,7 L 0,4 Z" fill="#A38DBC" transform="translate(478,615)"/>
<path d="M 0,0 L 3,1 L -6,10 L -7,6 Z" fill="#8B4A28" transform="translate(775,605)"/>
<path d="M 0,0 L 1,4 L -9,6 L -6,3 Z" fill="#D8C6B1" transform="translate(594,582)"/>
<path d="M 0,0 L 10,2 L 12,7 L 0,1 Z" fill="#9D7DEF" transform="translate(415,558)"/>
<path d="M 0,0 L 1,4 L -9,14 L -11,13 L -2,3 Z" fill="#6BFCFC" transform="translate(639,524)"/>
<path d="M 0,0 L 2,0 L 2,5 L -3,10 L -6,10 L 0,3 Z" fill="#965F5D" transform="translate(348,482)"/>
<path d="M 0,0 L -1,16 L -2,1 Z" fill="#D2CDBF" transform="translate(673,469)"/>
<path d="M 0,0 L 9,6 L 4,6 L -1,1 Z" fill="#D39CB1" transform="translate(345,466)"/>
<path d="M 0,0 L 12,9 L 7,10 L 3,3 L 0,2 Z" fill="#975F41" transform="translate(598,451)"/>
<path d="M 0,0 L 5,1 L 3,4 L -1,4 L -5,8 L -4,3 Z" fill="#283234" transform="translate(688,453)"/>
<path d="M 0,0 L 2,1 L -9,12 L -11,10 L -5,5 Z" fill="#D49B64" transform="translate(291,397)"/>
<path d="M 0,0 L 2,1 L -2,8 L -6,11 L -6,6 Z" fill="#3C6167" transform="translate(624,395)"/>
<path d="M 0,0 L 1,18 L -3,21 L -1,15 Z" fill="#DCA185" transform="translate(341,381)"/>
<path d="M 0,0 L 2,14 L -1,16 Z" fill="#6CF3F8" transform="translate(538,337)"/>
<path d="M 0,0 L 2,1 L 3,17 L 1,18 L -1,1 Z" fill="#7E4C39" transform="translate(628,255)"/>
<path d="M 0,0 L 2,0 L 1,3 L -4,8 L -9,11 L -8,7 Z" fill="#C68E5F" transform="translate(434,237)"/>
<path d="M 0,0 L 2,17 L 0,20 L -1,16 Z" fill="#8C5541" transform="translate(386,670)"/>
<path d="M 0,0 L 7,5 L 3,7 L -1,1 Z" fill="#B37147" transform="translate(315,663)"/>
<path d="M 0,0 L 11,7 L 0,4 Z" fill="#9E5E38" transform="translate(365,614)"/>
<path d="M 0,0 L 6,4 L 4,8 L 1,8 Z" fill="#B1704A" transform="translate(368,617)"/>
<path d="M 0,0 L 2,3 L -6,7 L -8,7 L -6,3 Z" fill="#CEA187" transform="translate(393,614)"/>
<path d="M 0,0 L 13,8 L 13,11 L 10,10 L 0,1 Z" fill="#B27041" transform="translate(246,599)"/>
<path d="M 0,0 L 13,10 L 13,12 L 9,10 L 0,2 Z" fill="#B06E3C" transform="translate(250,559)"/>
<path d="M 0,0 L 4,1 L 8,7 L -2,2 Z" fill="#B88176" transform="translate(471,554)"/>
<path d="M 0,0 L 12,0 L 13,2 L 2,3 L 2,1 Z" fill="#481F11" transform="translate(212,510)"/>
<path d="M 0,0 L -3,7 L -7,11 L -10,10 L -3,3 Z" fill="#9A5F42" transform="translate(312,498)"/>
<path d="M 0,0 L 0,3 L -7,9 L -11,8 L -3,2 Z" fill="#A06241" transform="translate(240,500)"/>
<path d="M 0,0 L 12,7 L 10,10 L 3,3 Z" fill="#A7643E" transform="translate(801,439)"/>
<path d="M 0,0 L 3,1 L 3,10 L 1,11 L 0,7 Z" fill="#B07248" transform="translate(556,432)"/>
<path d="M 0,0 L 4,11 L 0,11 Z" fill="#9B6345" transform="translate(596,417)"/>
<path d="M 0,0 L 2,1 L -4,10 L -6,11 L -3,2 Z" fill="#4DECF0" transform="translate(630,414)"/>
<path d="M 0,0 L 3,1 L -8,12 L -3,2 L 0,2 Z" fill="#372F28" transform="translate(260,383)"/>
<path d="M 0,0 L 1,9 L -2,11 L -2,2 Z" fill="#D2B08E" transform="translate(537,380)"/>
<path d="M 0,0 L 9,1 L -7,4 L -4,1 Z" fill="#62F2F6" transform="translate(506,321)"/>
<path d="M 0,0 L 13,13 L 0,2 Z" fill="#E1BB96" transform="translate(521,142)"/>
<path d="M 0,0 L 7,5 L 6,8 L -1,1 Z" fill="#9EA89C" transform="translate(482,762)"/>
<path d="M 0,0 L 1,7 L -3,10 L -3,3 L 0,3 Z" fill="#5B3022" transform="translate(649,726)"/>
<path d="M 0,0 L 6,5 L 6,12 L 0,2 Z" fill="#52EFF2" transform="translate(534,715)"/>
<path d="M 0,0 L 3,0 L 4,9 L 2,10 Z" fill="#6EE7F9" transform="translate(504,632)"/>
<path d="M 0,0 L 4,1 L 1,10 L -1,8 Z" fill="#C2C2B5" transform="translate(535,632)"/>
<path d="M 0,0 L 2,0 L 0,4 L -6,9 L -9,8 L -4,3 Z" fill="#65311B" transform="translate(362,632)"/>
<path d="M 0,0 L 5,1 L 9,7 L 4,6 Z" fill="#A4B7F4" transform="translate(484,599)"/>
<path d="M 0,0 L 2,1 L -6,10 L -8,10 L -6,6 Z" fill="#B37344" transform="translate(663,579)"/>
<path d="M 0,0 L 2,0 L 1,3 L -9,8 L -7,4 Z" fill="#48E7ED" transform="translate(575,574)"/>
<path d="M 0,0 L 2,1 L -5,8 L -9,7 L -3,2 Z" fill="#8F4E28" transform="translate(822,543)"/>
<path d="M 0,0 L 10,6 L 12,10 L 0,1 Z" fill="#C68851" transform="translate(165,516)"/>
<path d="M 0,0 L 9,9 L 6,9 L -1,2 Z" fill="#512718" transform="translate(282,515)"/>
<path d="M 0,0 L 7,5 L 7,10 L 3,8 L 0,2 Z" fill="#6D3928" transform="translate(775,495)"/>
<path d="M 0,0 L 5,3 L 7,8 L 1,6 Z" fill="#A66843" transform="translate(594,487)"/>
<path d="M 0,0 L 11,0 L 14,4 L 3,2 Z" fill="#3BDAE0" transform="translate(646,403)"/>
<path d="M 0,0 L 2,10 L -6,1 L -1,3 Z" fill="#AD6D72" transform="translate(408,396)"/>
<path d="M 0,0 L 3,3 L 0,16 Z" fill="#A06849" transform="translate(432,377)"/>
<path d="M 0,0 L 1,4 L -6,9 L -8,9 L -7,6 Z" fill="#E1BA98" transform="translate(695,371)"/>
<path d="M 0,0 L 8,10 L 8,12 L 4,10 L 0,5 Z" fill="#50E6ED" transform="translate(493,348)"/>
<path d="M 0,0 L 7,11 L 4,11 L -1,4 Z" fill="#4C2818" transform="translate(294,350)"/>
<path d="M 0,0 L 3,1 L -9,12 L -8,8 Z" fill="#918375" transform="translate(484,303)"/>
<path d="M 0,0 L 1,2 L -6,9 L -10,11 L -3,2 Z" fill="#C89162" transform="translate(439,223)"/>
<path d="M 0,0 L 2,2 L 2,15 L 1,10 L -1,10 Z" fill="#78422D" transform="translate(508,867)"/>
<path d="M 0,0 L 10,9 L 5,8 L -1,1 Z" fill="#693724" transform="translate(704,670)"/>
<path d="M 0,0 L 0,3 L -9,12 L -5,4 Z" fill="#AC7150" transform="translate(740,649)"/>
<path d="M 0,0 L 5,4 L -3,5 L -4,1 L 0,2 Z" fill="#B57244" transform="translate(308,615)"/>
<path d="M 0,0 L 2,1 L 0,10 L -2,10 L -2,1 Z" fill="#9C614A" transform="translate(431,597)"/>
<path d="M 0,0 L 3,1 L -6,8 L -9,8 L -4,3 Z" fill="#303D46" transform="translate(559,600)"/>
<path d="M -3,2 L -1,2 L -3,6 L -7,8 L -9,5 Z" fill="#89543F" transform="translate(692,582)"/>
<path d="M 0,0 L 9,5 L 10,8 L 5,6 Z" fill="#AF6F40" transform="translate(211,576)"/>
<path d="M 0,0 L 1,3 L -7,10 L -9,9 L -2,1 Z" fill="#D29362" transform="translate(687,559)"/>
<path d="M 0,0 L 1,3 L -9,11 L -10,8 L -4,4 Z" fill="#DEA97E" transform="translate(794,536)"/>
<path d="M 0,0 L 6,5 L 0,5 L -2,1 Z" fill="#CF935D" transform="translate(153,515)"/>
<path d="M 0,0 L 11,7 L 10,9 L 1,2 Z" fill="#9E623E" transform="translate(580,450)"/>
<path d="M 0,0 L 8,3 L 7,6 L 3,5 Z" fill="#9A5833" transform="translate(778,452)"/>
<path d="M 0,0 L 2,0 L 3,11 L 0,11 Z" fill="#5D8381" transform="translate(607,427)"/>
<path d="M 0,0 L 10,1 L -1,4 L -7,4 L -6,2 Z" fill="#5DF6F7" transform="translate(647,410)"/>
<path d="M 0,0 L 4,1 L 12,10 L 0,2 Z" fill="#93532D" transform="translate(739,384)"/>
<path d="M 0,0 L 1,4 L -6,11 L -9,10 L -1,3 Z" fill="#D29F6A" transform="translate(311,376)"/>
<path d="M 0,0 L 4,3 L 0,10 Z" fill="#D3AD87" transform="translate(479,374)"/>
<path d="M 0,0 L 2,0 L 5,9 L 2,9 L 0,5 Z" fill="#64F0F7" transform="translate(484,347)"/>
<path d="M 0,0 L 4,1 L -4,7 L -6,5 Z" fill="#EAC29C" transform="translate(722,348)"/>
<path d="M 0,0 L 2,0 L 3,12 L 1,13 L 0,10 Z" fill="#BC885B" transform="translate(560,337)"/>
<path d="M 0,0 L 2,1 L -8,12 L -10,11 L -3,3 Z" fill="#D29C69" transform="translate(436,293)"/>
<path d="M 0,0 L 1,2 L -9,11 L -11,9 L -3,2 Z" fill="#CC9465" transform="translate(392,267)"/>
<path d="M 0,0 L 7,2 L 0,8 Z" fill="#996E54" transform="translate(492,772)"/>
<path d="M 0,0 L 4,9 L 3,13 L 1,13 L 1,5 L -1,5 Z" fill="#955533" transform="translate(559,769)"/>
<path d="M 0,0 L 3,19 L 0,17 Z" fill="#958471" transform="translate(465,723)"/>
<path d="M 0,0 L 2,11 L -1,9 L -1,1 Z" fill="#9E5932" transform="translate(330,688)"/>
<path d="M 0,0 L 6,5 L 6,10 L 1,3 Z" fill="#64311C" transform="translate(328,623)"/>
<path d="M 0,0 L 7,4 L 6,7 L -1,2 Z" fill="#B06E42" transform="translate(268,618)"/>
<path d="M 0,0 L 9,8 L 6,8 L 0,2 Z" fill="#411B10" transform="translate(371,607)"/>
<path d="M 0,0 L 2,0 L 0,4 L -6,9 L -8,7 L 0,2 Z" fill="#A2653D" transform="translate(632,599)"/>
<path d="M 0,0 L 5,2 L 6,5 L 2,6 L -1,2 Z" fill="#99655C" transform="translate(423,587)"/>
<path d="M 0,0 L 3,1 L 2,4 L -5,5 L -3,1 Z" fill="#9CFEFE" transform="translate(595,559)"/>
<path d="M 0,0 L 2,2 L -5,9 L -7,9 L -5,5 Z" fill="#B88F79" transform="translate(711,550)"/>
<path d="M 0,0 L 2,1 L -6,7 L -8,6 L -3,1 Z" fill="#447A86" transform="translate(615,525)"/>
<path d="M 0,0 L 3,0 L 6,10 L 4,12 L 1,5 Z" fill="#986092" transform="translate(354,513)"/>
<path d="M 0,0 L 2,0 L 2,9 L -3,5 L -1,3 Z" fill="#2B0E06" transform="translate(278,508)"/>
<path d="M 0,0 L 4,3 L -14,2 L -1,1 Z" fill="#A86D4B" transform="translate(734,506)"/>
<path d="M 0,0 L 12,11 L 0,2 Z" fill="#743F2B" transform="translate(745,482)"/>
<path d="M 0,0 L 3,1 L -5,7 L -7,7 L -5,3 Z" fill="#E4CDBA" transform="translate(539,473)"/>
<path d="M 0,0 L 4,1 L 8,6 L 3,5 L -1,1 Z" fill="#B88B68" transform="translate(689,459)"/>
<path d="M 0,0 L 2,1 L -8,11 L -10,11 L -9,8 L -1,1 Z" fill="#A56743" transform="translate(291,446)"/>
<path d="M 0,0 L 1,11 L -2,12 L -1,2 Z" fill="#ADA79B" transform="translate(696,427)"/>
<path d="M 0,0 L 2,0 L 1,3 L -7,10 L -10,10 Z" fill="#B27443" transform="translate(238,432)"/>
<path d="M 0,0 L 2,2 L -7,8 L -10,7 Z" fill="#281E15" transform="translate(607,425)"/>
<path d="M 0,0 L 3,1 L -6,11 L -7,7 Z" fill="#B280F2" transform="translate(362,413)"/>
<path d="M 0,0 L 12,2 L -2,4 Z" fill="#4AF2F5" transform="translate(643,404)"/>
<path d="M 0,0 L -1,14 L -2,4 Z" fill="#D49666" transform="translate(571,396)"/>
<path d="M 0,0 L 12,0 L 13,4 L 0,2 Z" fill="#C88A8A" transform="translate(373,384)"/>
<path d="M 0,0 L 2,0 L -4,10 L -6,10 L -5,5 Z" fill="#382B27" transform="translate(675,383)"/>
<path d="M 0,0 L 2,0 L 2,8 L -1,8 L -1,1 Z" fill="#854F39" transform="translate(689,362)"/>
<path d="M 0,0 L 3,3 L -3,7 L -5,5 Z" fill="#E6CBA3" transform="translate(292,354)"/>
<path d="M 0,0 L 2,1 L 3,10 L 1,13 L 0,9 Z" fill="#754130" transform="translate(671,323)"/>
<path d="M 0,0 L 11,0 L 9,4 L 3,3 L 3,1 Z" fill="#0A8B9F" transform="translate(506,323)"/>
<path d="M 0,0 L 1,16 L -3,12 L -1,8 Z" fill="#DEA778" transform="translate(508,225)"/>
<path d="M 0,0 L 0,4 L -7,11 L -9,10 Z" fill="#D7A16E" transform="translate(488,209)"/>
<path d="M 0,0 L 3,3 L -3,8 L -3,3 Z" fill="#462017" transform="translate(616,776)"/>
<path d="M 0,0 L 3,1 L 0,10 Z" fill="#663527" transform="translate(388,706)"/>
<path d="M 0,0 L 2,1 L -6,9 L -8,7 Z" fill="#340E03" transform="translate(337,657)"/>
<path d="M 0,0 L 0,3 L -9,11 L -9,8 L -1,1 Z" fill="#9B5833" transform="translate(699,647)"/>
<path d="M 0,0 L 7,5 L 1,6 L 0,1 Z" fill="#C98858" transform="translate(270,600)"/>
<path d="M 0,0 L 2,2 L -5,9 L -7,7 Z" fill="#47E3EB" transform="translate(541,596)"/>
<path d="M 0,0 L 4,4 L -5,3 L -2,1 Z" fill="#A87D60" transform="translate(593,586)"/>
<path d="M 0,0 L 2,2 L -5,9 L -7,7 Z" fill="#A97F6C" transform="translate(689,572)"/>
<path d="M 0,0 L 3,0 L 8,6 L 8,8 L 0,2 Z" fill="#B1744D" transform="translate(592,500)"/>
<path d="M 0,0 L 6,2 L 6,6 L 3,6 L 0,1 Z" fill="#BB8864" transform="translate(677,475)"/>
<path d="M 0,0 L 3,1 L -7,9 L -9,8 Z" fill="#B07565" transform="translate(342,468)"/>
<path d="M 0,0 L 3,1 L 0,7 L -3,9 L -4,6 Z" fill="#AF704C" transform="translate(294,459)"/>
<path d="M 0,0 L 2,14 L -1,11 Z" fill="#CA8B5E" transform="translate(568,429)"/>
<path d="M 0,0 L 7,6 L 6,9 L 1,5 Z" fill="#8F4D2C" transform="translate(794,430)"/>
<path d="M 0,0 L 4,1 L 5,4 L -3,6 L -1,2 Z" fill="#482D91" transform="translate(363,400)"/>
<path d="M 0,0 L 1,9 L -3,9 L -1,2 Z" fill="#8B6354" transform="translate(644,377)"/>
<path d="M 0,0 L 2,2 L -6,9 L -8,7 Z" fill="#5B3326" transform="translate(694,366)"/>
<path d="M 0,0 L 1,4 L -4,8 L -5,5 Z" fill="#E4D4BB" transform="translate(544,759)"/>
<path d="M 0,0 L 2,4 L 0,9 L -2,6 L -1,1 Z" fill="#A15D38" transform="translate(593,757)"/>
<path d="M 0,0 L 5,5 L 4,8 L 2,8 L -1,2 Z" fill="#688480" transform="translate(548,704)"/>
<path d="M 0,0 L 2,2 L 2,11 L -1,11 Z" fill="#AD693D" transform="translate(342,698)"/>
<path d="M 0,0 L 1,3 L -4,9 L -6,8 L -4,4 Z" fill="#377B86" transform="translate(483,696)"/>
<path d="M 0,0 L 1,7 L -3,8 L -1,1 Z" fill="#9D8B7B" transform="translate(488,684)"/>
<path d="M 0,0 L 3,1 L -5,9 L -6,6 L -1,1 Z" fill="#844422" transform="translate(710,644)"/>
<path d="M 0,0 L 3,2 L 2,7 L 0,10 L -1,4 Z" fill="#B38676" transform="translate(484,638)"/>
<path d="M 0,0 L 5,2 L 6,7 L 3,7 L 0,3 Z" fill="#B47047" transform="translate(340,629)"/>
<path d="M 0,0 L 1,2 L -5,9 L -6,5 Z" fill="#DAA989" transform="translate(381,621)"/>
<path d="M 0,0 L 2,1 L 1,9 L -1,10 L -2,2 Z" fill="#804934" transform="translate(396,615)"/>
<path d="M 0,0 L 10,9 L 0,2 Z" fill="#A7673C" transform="translate(311,567)"/>
<path d="M 0,0 L 10,8 L 7,8 L 0,2 Z" fill="#A57250" transform="translate(539,476)"/>
<path d="M 0,0 L 1,3 L -6,8 L -7,5 Z" fill="#E0B999" transform="translate(589,439)"/>
<path d="M 0,0 L 2,2 L -6,7 L -8,5 Z" fill="#573D2F" transform="translate(605,424)"/>
<path d="M 0,0 L 2,1 L 1,5 L -4,8 L -2,2 Z" fill="#486365" transform="translate(615,405)"/>
<path d="M 0,0 L 1,3 L -5,8 L -7,8 L -6,5 Z" fill="#341F15" transform="translate(678,383)"/>
<path d="M 0,0 L 2,1 L 2,7 L -1,9 L -2,4 Z" fill="#C08865" transform="translate(421,358)"/>
<path d="M 0,0 L 4,3 L 4,9 L 2,5 L -1,8 Z" fill="#A36A4A" transform="translate(406,353)"/>
<path d="M 0,0 L 1,7 L -1,10 L -3,10 L -1,1 Z" fill="#D4D3C5" transform="translate(555,348)"/>
<path d="M 0,0 L 10,10 L 2,5 Z" fill="#9D6E5A" transform="translate(667,290)"/>
<path d="M 0,0 L 2,2 L 1,7 L -2,9 L -2,4 Z" fill="#864931" transform="translate(553,832)"/>
<path d="M 0,0 L 1,9 L -2,8 L -2,2 Z" fill="#8C4A2E" transform="translate(549,825)"/>
<path d="M 0,0 L 1,8 L -4,5 L -2,4 Z" fill="#9E603D" transform="translate(319,679)"/>
<path d="M 0,0 L 2,0 L 0,13 L -1,1 Z" fill="#985733" transform="translate(576,655)"/>
<path d="M 0,0 L 1,2 L -2,7 L -5,8 L -4,4 Z" fill="#66F5FA" transform="translate(527,614)"/>
<path d="M -4,3 L -2,3 L -4,7 L -8,10 L -8,7 Z" fill="#6D3D2E" transform="translate(682,611)"/>
<path d="M 0,0 L 2,1 L -6,8 L -8,6 Z" fill="#05899E" transform="translate(553,589)"/>
<path d="M 0,0 L 0,3 L -7,9 L -9,8 L -5,3 Z" fill="#D29361" transform="translate(718,529)"/>
<path d="M 0,0 L 9,6 L 7,8 L 0,2 Z" fill="#B47643" transform="translate(181,516)"/>
<path d="M 0,0 L 8,7 L 2,5 Z" fill="#884A80" transform="translate(398,513)"/>
<path d="M 0,0 L 14,0 L 0,4 Z" fill="#CC9E83" transform="translate(747,514)"/>
<path d="M 0,0 L 9,6 L 8,9 L 0,1 Z" fill="#976547" transform="translate(619,485)"/>
<path d="M 0,0 L 3,0 L 2,6 L 0,8 L -2,5 Z" fill="#DCACB6" transform="translate(412,447)"/>
<path d="M 0,0 L 11,0 L 4,3 L 0,1 Z" fill="#0392A2" transform="translate(646,413)"/>
<path d="M 0,0 L 2,1 L -7,9 L -7,6 Z" fill="#D39E76" transform="translate(309,414)"/>
<path d="M 0,0 L 6,3 L 5,6 L -1,2 Z" fill="#9A654B" transform="translate(699,405)"/>
<path d="M 0,0 L 5,1 L 2,3 L -8,5 L -5,2 Z" fill="#E4A3AA" transform="translate(362,385)"/>
<path d="M 0,0 L 8,4 L 8,7 L 5,7 L 0,2 Z" fill="#B1CCCC" transform="translate(484,375)"/>
<path d="M 0,0 L 1,7 L 4,8 L 0,12 Z" fill="#88523C" transform="translate(698,351)"/>
<path d="M 0,0 L 3,1 L 2,6 L -1,8 L -1,1 Z" fill="#A46C4E" transform="translate(418,313)"/>
<path d="M 0,0 L 2,3 L -5,8 L -7,7 Z" fill="#E2D6B4" transform="translate(349,296)"/>
<path d="M 0,0 L 4,2 L 1,11 Z" fill="#D3A072" transform="translate(566,188)"/>
<path d="M 0,0 L 2,0 L 0,4 L -6,9 L -6,6 L 0,2 Z" fill="#534E46" transform="translate(474,167)"/>
<path d="M 0,0 L 2,0 L 2,8 L -2,4 Z" fill="#96532F" transform="translate(448,810)"/>
<path d="M 0,0 L 3,0 L 4,3 L -2,7 L -4,6 L 0,1 Z" fill="#3C8996" transform="translate(489,690)"/>
<path d="M 0,0 L 4,8 L -1,7 Z" fill="#AAABA0" transform="translate(533,638)"/>
<path d="M 0,0 L 9,4 L 7,7 L 0,1 Z" fill="#A8663A" transform="translate(306,630)"/>
<path d="M 0,0 L 2,0 L 2,6 L -1,8 L -1,1 Z" fill="#78422D" transform="translate(389,619)"/>
<path d="M 0,0 L 2,2 L -6,7 L -8,5 Z" fill="#35251C" transform="translate(540,470)"/>
<path d="M 0,0 L 2,2 L -6,8 L -6,5 Z" fill="#BD7C4B" transform="translate(187,468)"/>
<path d="M 0,0 L 2,2 L -4,6 L -7,5 Z" fill="#F1C8A8" transform="translate(581,445)"/>
<path d="M 0,0 L 3,1 L -4,8 L -6,6 L -1,3 Z" fill="#4C3F34" transform="translate(216,428)"/>
<path d="M 0,0 L 2,0 L 3,8 L 0,10 Z" fill="#BE8156" transform="translate(473,427)"/>
<path d="M 0,0 L 2,2 L -1,6 L -5,8 L -3,3 Z" fill="#432C91" transform="translate(346,416)"/>
<path d="M 0,0 L 2,2 L -4,8 L -6,7 Z" fill="#C88C58" transform="translate(294,404)"/>
<path d="M 0,0 L 4,3 L 3,7 L -1,10 Z" fill="#AE6F4B" transform="translate(596,351)"/>
<path d="M 0,0 L 5,0 L 6,5 L -2,2 Z" fill="#CC8D5B" transform="translate(722,351)"/>
<path d="M 0,0 L 4,4 L 5,10 L 1,6 Z" fill="#84523D" transform="translate(664,286)"/>
<path d="M 0,0 L 2,0 L 0,4 L -5,8 L -4,4 Z" fill="#DFD4B8" transform="translate(398,246)"/>
<path d="M 0,0 L 6,5 L 2,6 L 0,3 Z" fill="#D4AA7F" transform="translate(555,177)"/>
<path d="M 0,0 L 3,1 L 0,11 Z" fill="#683A2B" transform="translate(436,736)"/>
<path d="M 0,0 L 7,4 L 7,6 L 2,5 Z" fill="#8F5C48" transform="translate(703,676)"/>
<path d="M 0,0 L 1,6 L -1,6 L -2,10 L -2,2 Z" fill="#975B41" transform="translate(431,646)"/>
<path d="M 0,0 L 2,1 Z M -1,1 L -2,8 L -6,7 Z" fill="#BF8059" transform="translate(644,607)"/>
<path d="M 0,0 L 2,0 L 0,4 L -5,7 L -3,3 Z" fill="#B8784F" transform="translate(785,598)"/>
<path d="M 0,0 L 8,4 L 5,6 L -1,3 Z" fill="#443024" transform="translate(585,588)"/>
<path d="M 0,0 L 6,6 L 1,6 L -1,1 Z" fill="#67331C" transform="translate(290,586)"/>
<path d="M 0,0 L 5,0 L 6,5 L 0,2 Z" fill="#7757A7" transform="translate(484,569)"/>
<path d="M 0,0 L 7,4 L 5,6 L 1,4 Z" fill="#985F4D" transform="translate(357,552)"/>
<path d="M 0,0 L 8,8 L 4,9 L 2,4 Z" fill="#BC9FF2" transform="translate(388,535)"/>
<path d="M 0,0 L 2,1 L -6,9 L -7,6 Z" fill="#AD7E58" transform="translate(667,532)"/>
<path d="M 0,0 L 3,4 L 0,13 Z" fill="#03738C" transform="translate(517,502)"/>
<path d="M 0,0 L 1,9 L -2,12 L -1,4 Z" fill="#048191" transform="translate(657,495)"/>
<path d="M 0,0 L 2,2 L 0,4 L -6,5 Z" fill="#A2633F" transform="translate(250,489)"/>
<path d="M 0,0 L 3,1 L -5,8 L -5,5 Z" fill="#D9A273" transform="translate(166,484)"/>
<path d="M 0,0 L 2,1 L 1,5 L -4,7 L -4,2 L -1,2 Z" fill="#AA6C4B" transform="translate(284,485)"/>
<path d="M 0,0 L 7,3 L 8,7 L 0,2 Z" fill="#A56846" transform="translate(603,472)"/>
<path d="M 0,0 L 8,2 L 7,5 L 3,4 Z" fill="#AAB2A6" transform="translate(623,467)"/>
<path d="M 0,0 L 8,6 L 4,6 L 0,2 Z" fill="#945433" transform="translate(801,464)"/>
<path d="M 0,0 L 2,2 L 1,7 L -1,11 L -1,3 Z" fill="#0E9AA5" transform="translate(633,425)"/>
<path d="M 0,0 L 4,1 L 10,8 L 0,1 Z" fill="#A07058" transform="translate(701,425)"/>
<path d="M 0,0 L 9,8 L 0,2 Z" fill="#98582F" transform="translate(756,421)"/>
<path d="M 0,0 L 3,3 L 3,8 L 1,8 L -1,2 Z" fill="#975880" transform="translate(410,407)"/>
<path d="M 0,0 L 8,8 L 0,2 Z" fill="#C18C68" transform="translate(759,383)"/>
<path d="M 0,0 L 1,10 L -2,7 Z" fill="#B57955" transform="translate(587,375)"/>
<path d="M 0,0 L 4,1 L -1,6 L -4,6 L -2,2 Z" fill="#FADBB2" transform="translate(300,346)"/>
<path d="M 0,0 L 3,1 L -3,8 L -4,4 Z" fill="#3D1609" transform="translate(507,252)"/>
<path d="M 0,0 L 3,0 L 3,2 L -5,8 Z" fill="#DBA471" transform="translate(442,253)"/>
<path d="M 0,0 L 2,1 L 0,4 L -4,8 L -6,8 L -4,4 Z" fill="#B27548" transform="translate(441,248)"/>
<path d="M 0,0 L 2,1 L -1,9 L -1,1 Z" fill="#803F23" transform="translate(537,809)"/>
<path d="M 0,0 L 3,7 L -1,10 Z" fill="#844629" transform="translate(615,768)"/>
<path d="M 0,0 L 2,0 L 2,7 L 0,9 L -1,3 Z" fill="#5A2D20" transform="translate(408,730)"/>
<path d="M 0,0 L 5,4 L 7,10 L 2,5 Z" fill="#6F7064" transform="translate(544,697)"/>
<path d="M 0,0 L 6,2 L 8,6 L 0,2 Z" fill="#AC693D" transform="translate(285,649)"/>
<path d="M 0,0 L 1,3 L -5,8 L -4,4 Z" fill="#BB784E" transform="translate(720,631)"/>
<path d="M 0,0 L 2,0 L 3,6 L 0,7 L -1,1 Z" fill="#70D1F2" transform="translate(503,626)"/>
<path d="M 0,0 L 5,3 L 4,6 L 1,6 Z" fill="#B08697" transform="translate(478,619)"/>
<path d="M 0,0 L 4,1 L 8,6 L 4,5 Z" fill="#451804" transform="translate(306,605)"/>
<path d="M 0,0 L 3,1 L -2,6 L -5,5 Z" fill="#B7774C" transform="translate(744,588)"/>
<path d="M -1,1 L 1,3 L -3,7 L -5,7 L -3,2 Z" fill="#734332" transform="translate(694,577)"/>
<path d="M 0,0 L 2,2 L -3,7 L -5,7 L -3,3 Z" fill="#C89F87" transform="translate(717,544)"/>
<path d="M 0,0 L 8,5 L 8,7 L 0,2 Z" fill="#A86A39" transform="translate(210,539)"/>
<path d="M 0,0 L 2,8 L 0,9 L -1,2 Z" fill="#B696F2" transform="translate(373,509)"/>
<path d="M 0,0 L 4,1 L 5,5 L 0,4 Z" fill="#874629" transform="translate(845,496)"/>
<path d="M 0,0 L 7,6 L 6,8 L 0,4 Z" fill="#AD704C" transform="translate(618,491)"/>
<path d="M 0,0 L 3,1 L 5,6 L 2,6 L -1,2 Z" fill="#B2734D" transform="translate(591,485)"/>
<path d="M 0,0 L 8,6 L 0,2 Z" fill="#9E6F51" transform="translate(674,486)"/>
<path d="M 0,0 L 3,1 L -2,7 L -4,7 L -2,3 Z" fill="#A56D59" transform="translate(324,472)"/>
<path d="M 0,0 L 3,4 L -2,10 L -4,9 L -1,6 Z" fill="#AD706A" transform="translate(335,458)"/>
<path d="M 0,0 L 3,1 L -2,6 L -5,5 Z" fill="#683737" transform="translate(330,453)"/>
<path d="M 0,0 L 4,2 L 7,8 L 0,2 Z" fill="#481721" transform="translate(331,399)"/>
<path d="M 0,0 L 6,0 L 6,3 L -4,2 Z" fill="#3C565B" transform="translate(646,386)"/>
<path d="M 0,0 L 1,7 L -2,8 L -3,3 L 0,2 Z" fill="#D7B089" transform="translate(545,373)"/>
<path d="M 0,0 L 6,6 L -1,3 Z" fill="#B3815E" transform="translate(748,372)"/>
<path d="M 0,0 L 4,1 L 4,3 L -3,4 L 0,2 Z" fill="#B6FFFE" transform="translate(522,362)"/>
<path d="M 0,0 L 7,5 L -1,1 Z" fill="#814B2F" transform="translate(428,306)"/>
<path d="M 0,0 L 1,3 L -4,7 L -4,3 Z" fill="#E0AB75" transform="translate(464,282)"/>
<path d="M 0,0 L 2,0 L 0,4 L -4,5 Z" fill="#C68B5A" transform="translate(499,170)"/>
<path d="M 0,0 L 8,9 L 0,2 Z" fill="#DBB591" transform="translate(542,163)"/>
<path d="M 0,0 L 4,4 L 1,6 L -2,1 Z" fill="#7B4C3A" transform="translate(690,663)"/>
<path d="M 0,0 L 2,2 L 1,7 L -1,10 L -1,3 Z" fill="#A47159" transform="translate(482,642)"/>
<path d="M 0,0 L 2,3 L -4,8 L -5,6 L 0,3 Z" fill="#9C5B33" transform="translate(744,623)"/>
<path d="M 0,0 L 1,5 L 3,5 L 0,11 Z" fill="#C68959" transform="translate(589,607)"/>
<path d="M 0,0 L 2,1 L -6,7 L -4,2 Z" fill="#027B92" transform="translate(567,581)"/>
<path d="M 0,0 L 4,2 L 4,5 L -3,2 Z" fill="#B69EF7" transform="translate(463,574)"/>
<path d="M 0,0 L 6,5 L 4,6 L -1,3 Z" fill="#BEA3F7" transform="translate(448,566)"/>
<path d="M 0,0 L 2,1 L -1,4 L -5,5 L -6,3 Z" fill="#46E1E8" transform="translate(578,564)"/>
<path d="M 0,0 L 2,2 L -6,6 L -4,2 Z" fill="#44E8ED" transform="translate(612,554)"/>
<path d="M 0,0 L 0,3 L -5,6 L -8,5 Z" fill="#927B6E" transform="translate(560,552)"/>
<path d="M 0,0 L 6,4 L 6,7 L 0,2 Z" fill="#713F30" transform="translate(329,551)"/>
<path d="M 0,0 L 1,3 L -4,8 L -4,5 Z" fill="#E5CCAF" transform="translate(659,536)"/>
<path d="M 0,0 L 1,6 L 3,6 L 0,12 Z" fill="#9A7E71" transform="translate(534,517)"/>
<path d="M 0,0 L 8,4 L 8,6 L 3,4 Z" fill="#CA898F" transform="translate(408,521)"/>
<path d="M 0,0 L 4,1 L 9,7 L 5,5 Z" fill="#DEA26B" transform="translate(175,516)"/>
<path d="M 0,0 L 2,1 L -5,8 L -6,6 L -1,1 Z" fill="#C0814E" transform="translate(205,482)"/>
<path d="M 0,0 L 2,0 L 0,4 L -3,7 L -4,4 Z" fill="#D6A581" transform="translate(259,461)"/>
<path d="M 0,0 L 1,4 L -2,9 L -2,1 Z" fill="#9A7D64" transform="translate(612,405)"/>
<path d="M 0,0 L -2,8 L -4,4 Z" fill="#D79E67" transform="translate(286,389)"/>
<path d="M 0,0 L 3,1 L -4,6 L -2,1 Z" fill="#ECB3AE" transform="translate(349,390)"/>
<path d="M 0,0 L 2,1 L -5,6 L -4,1 Z" fill="#0C96A9" transform="translate(522,369)"/>
<path d="M 0,0 L 2,8 L -1,9 Z" fill="#9E6548" transform="translate(433,362)"/>
<path d="M 0,0 L 2,1 L -2,7 L -5,6 Z" fill="#C18457" transform="translate(447,242)"/>
</svg>"""


def generate_svg(variant: str = DEFAULT_VARIANT) -> str:
    """Generate the SVG XML string for the specified brand mark variant."""
    return _MASTER_SVG_TEMPLATE


def build_svg_logo(output_path: Path, variant: str = DEFAULT_VARIANT) -> None:
    """Build the resolution-independent vector logo at the specified output path."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    svg_text = generate_svg(variant=variant)
    output_path.write_text(svg_text, encoding="utf-8")


def export_diamond_cuts(output_dir: Path | None = None) -> dict[str, Path]:
    """Export multi-resolution production cuts (master, 500x500 avatar, 180x180 touch, and favicon suite)."""
    out_dir = output_dir or (Path(__file__).resolve().parents[3] / "assets" / "diamond_cuts")
    out_dir.mkdir(parents=True, exist_ok=True)

    master_svg = out_dir / "parquet-diamond.svg"
    build_svg_logo(master_svg, variant="master")

    master_png = out_dir / "parquet-diamond-1000x1000.png"
    render_svg(master_svg, master_png, 1000, 1000)

    img = Image.open(master_png).convert("RGBA")
    results: dict[str, Path] = {
        "svg": master_svg,
        "master_png": master_png,
    }

    # 500x500 Avatar Cut
    av500 = img.resize((500, 500), Image.Resampling.LANCZOS)
    p500 = out_dir / "parquet-diamond-avatar-500x500.png"
    av500.save(p500)
    results["avatar_500"] = p500

    # 180x180 Touch & Web Cut
    av180 = img.resize((180, 180), Image.Resampling.LANCZOS)
    p180 = out_dir / "parquet-diamond-avatar-180x180.png"
    av180.save(p180)
    results["avatar_180"] = p180

    # Apple Touch Icon
    touch_path = out_dir / "apple-touch-icon.png"
    av180.save(touch_path)
    results["apple_touch"] = touch_path

    # Favicon PNG cuts (512, 48, 32, 16)
    for sz in (512, 48, 32, 16):
        fav = img.resize((sz, sz), Image.Resampling.LANCZOS)
        fav_path = out_dir / f"favicon-{sz}.png"
        fav.save(fav_path)
        results[f"favicon_{sz}"] = fav_path

    # Favicon ICO
    ico_path = out_dir / "favicon.ico"
    img.save(ico_path, format="ICO", sizes=[(48, 48), (32, 32), (16, 16)])
    results["favicon_ico"] = ico_path

    return results
