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
from shared_utilities.image_drift.variants import resolve_variant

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

_MASTER_SVG_TEMPLATE = """<svg version="1.1" xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" role="img" aria-label="Parquet.SourceGenerator Logo">
<title>Parquet.SourceGenerator Logo</title>
<desc>Smooth Geometric Git Tree with Applied SVG Glow</desc>
<g id="wood-parquet-field">
<path d="M 0,0 L 1024,0 L 1024,1024 L 0,1024 Z" fill="#19222F" transform="translate(0,0)" />
<path d="M 0,0 L 65,65 L 65,305 L 17,336 L 17,242 L 28,234 L 34,226 L 39,213 L 39,195 L 28,175 L 9,164 L 0,163 Z" fill="#D5A370" transform="translate(514,138)" />
<path d="M 0,0 L 22,12 L 34,23 L 45,42 L 49,62 L 49,102 L 33,115 L 28,124 L 26,148 L 30,159 L 42,174 L 54,180 L 65,182 L 65,289 L 0,225 Z" fill="#BB7A54" transform="translate(445,591)" />
<path d="M 0,0 L 2,0 L 2,226 L -62,289 L -63,182 L -49,179 L -40,174 L -33,168 L -24,150 L -24,132 L -27,122 L -33,112 L -46,102 L -46,55 L -36,29 L -17,10 Z" fill="#C28156" transform="translate(577,591)" />
<path d="M 0,0 L 2,0 L 2,109 L -46,158 L -63,175 L -68,174 L -128,137 L -132,133 L -102,102 Z" fill="#C38958" transform="translate(508,139)" />
<path d="M 0,0 L 68,41 L 68,233 L 22,233 L 18,221 L 18,193 L 29,186 L 35,178 L 41,164 L 41,147 L 31,128 L 22,120 L 0,113 Z" fill="#BE7A56" transform="translate(373,277)" />
<path d="M 0,0 L 56,30 L 56,166 L 0,221 Z" fill="#CD9561" transform="translate(583,590)" />
<path d="M 0,0 L 2,0 L 2,220 L -54,165 L -54,29 L -15,8 Z" fill="#B4714D" transform="translate(439,591)" />
<path d="M 0,0 L 87,85 L 161,162 L 96,162 L -33,33 L -32,29 L -10,9 Z" fill="#C48658" transform="translate(722,348)" />
<path d="M 0,0 L 64,0 L 58,7 L -102,166 L -136,137 L -1,1 Z" fill="#CB8F5C" transform="translate(817,514)" />
<path d="M 0,0 L 64,0 L 200,135 L 168,166 L 164,164 L 1,2 Z" fill="#D09964" transform="translate(143,514)" />
<path d="M 0,0 L 2,0 L 31,38 L -86,155 L -152,155 L -152,153 L -1,2 Z" fill="#D4A272" transform="translate(292,355)" />
<path d="M 0,0 L 25,15 L 26,30 L 31,43 L 39,53 L 48,59 L 48,189 L 0,189 Z" fill="#D49F6B" transform="translate(445,321)" />
<path d="M 0,0 L 63,0 L 57,7 L -70,133 L -74,132 L -104,105 L -98,98 Z" fill="#B16F4E" transform="translate(749,514)" />
<path d="M 0,0 L 62,0 L 166,104 L 135,133 L 131,132 L 0,1 Z" fill="#C28656" transform="translate(213,514)" />
<path d="M 0,0 L 31,29 L 32,204 L 27,215 L 0,231 Z" fill="#C88B5A" transform="translate(583,208)" />
<path d="M 0,0 L 77,0 L 82,13 L 99,36 L 108,44 L 157,72 L 156,75 L 103,102 L 0,1 Z" fill="#B67350" transform="translate(281,514)" />
<path d="M 0,0 L 76,0 L -25,102 L -81,74 L -81,72 L -27,40 L -18,32 L -8,18 L -2,4 Z" fill="#CD9765" transform="translate(667,514)" />
<path d="M 0,0 L 129,128 L 65,128 L 7,69 L 9,43 L 0,23 L -13,13 L -11,9 Z" fill="#B3724E" transform="translate(684,382)" />
<path d="M 0,0 L 4,1 L 11,12 L 13,12 L 8,25 L 10,55 L -50,114 L -112,114 L -61,61 Z" fill="#BD7A56" transform="translate(324,396)" />
<path d="M 0,0 L 1,111 L -10,113 L -30,126 L -71,74 L -70,70 L -6,5 Z" fill="#D7A370" transform="translate(368,280)" />
<path d="M 0,0 L 22,12 L 34,23 L 45,42 L 49,62 L 49,102 L 33,115 L 28,124 L 23,155 L 22,131 L 31,107 L 32,28 L 19,16 L 14,237 L 0,225 Z" fill="#C7835B" transform="translate(445,591)" />
<path d="M 0,0 L 68,41 L 67,232 L 65,232 L 62,139 L 62,42 L 44,31 L 44,140 L 34,125 L 36,24 L 32,23 L 32,124 L 14,112 L 0,110 Z" fill="#C07F5B" transform="translate(373,277)" />
<path d="M 0,0 L 13,0 L 59,40 L 146,107 L 181,138 L 185,144 L 164,163 L 160,161 L 2,4 Z" fill="#CF9560" transform="translate(147,517)" />
<path d="M 0,0 L 33,32 L 33,148 L 20,150 L 0,163 Z" fill="#B3704D" transform="translate(618,243)" />
<path d="M 0,0 L 68,59 L 27,103 L 0,128 Z" fill="#B2704D" transform="translate(643,623)" />
<path d="M 0,0 L 1,128 L -67,61 L -1,1 Z" fill="#CF9866" transform="translate(380,623)" />
<path d="M 0,0 L 65,64 L 64,67 L 12,112 L 0,111 Z" fill="#B6724E" transform="translate(655,280)" />
<path d="M 0,0 L 26,1 L -43,65 L -84,112 L -126,154 L -139,142 L -137,138 L -39,34 L -3,1 Z" fill="#CB8F5C" transform="translate(828,516)" />
<path d="M 0,0 L 198,197 L 198,216 L 191,210 L 0,19 Z" fill="#754C38" transform="translate(312,689)" />
<path d="M 0,0 L 1,19 L -196,216 L -197,197 Z" fill="#724936" transform="translate(711,689)" />
<path d="M 0,0 L 96,0 L 96,64 L 12,16 L 0,3 Z" fill="#CC9563" transform="translate(398,513)" />
<path d="M 0,0 L 96,0 L 86,14 L 0,63 Z" fill="#AB6E4B" transform="translate(531,513)" />
<path d="M 0,0 L 7,3 L 6,95 L 10,188 L 19,188 L 13,89 L 16,13 L 18,14 L 17,90 L 22,188 L 31,188 L 24,86 L 24,40 L 27,48 L 33,51 L 43,163 L 43,189 L 0,189 Z" fill="#B57B4B" transform="translate(445,321)" />
<path d="M 0,0 L 169,167 L 169,186 L 162,180 L 0,18 Z" fill="#744C38" transform="translate(139,517)" />
<path d="M 0,0 L 34,31 L 76,64 L 108,94 L 155,131 L 163,137 L 182,137 L 182,139 L 117,139 L -12,10 L -10,7 L -5,7 L 143,138 L 155,137 L 103,96 L 79,73 L 28,31 L -1,3 Z" fill="#B5774E" transform="translate(701,371)" />
<path d="M 0,0 L 6,26 L 12,35 L 24,44 L 24,71 L 20,84 L 1,84 L -48,33 L -5,4 Z" fill="#C58C5E" transform="translate(609,426)" />
<path d="M 0,0 L 2,0 L 2,18 L -167,187 L -168,168 L -1,2 Z" fill="#744B37" transform="translate(884,516)" />
<path d="M 0,0 L 62,0 L 166,104 L 156,114 L 152,112 L 31,4 L 3,4 Z" fill="#CB8F5B" transform="translate(213,514)" />
<path d="M 0,0 L 3,4 L -55,66 L -103,110 L -127,136 L -62,75 L 4,5 L 10,11 L -31,50 L 9,14 L 11,13 L 12,17 L -46,75 L -83,108 L -112,140 L -142,140 L 0,2 Z" fill="#D5A16D" transform="translate(301,369)" />
<path d="M 0,0 L 23,22 L 21,164 L 13,161 L 15,86 L 11,15 L 9,15 L 13,84 L 12,160 L 0,159 Z" fill="#D6A36F" transform="translate(514,138)" />
<path d="M 0,0 L 1,35 L -71,106 L -91,95 L -91,92 L -5,5 Z" fill="#CF9664" transform="translate(508,204)" />
<path d="M 0,0 L 13,0 L 13,3 L -149,164 L -160,156 L -84,85 L -50,45 L -3,2 Z" fill="#C69061" transform="translate(864,516)" />
<path d="M 0,0 L 10,10 L 8,13 L -21,40 L -67,89 L -136,154 L -151,154 L -1,2 Z" fill="#D5A06E" transform="translate(292,355)" />
<path d="M 0,0 L 32,29 L 84,87 L 90,86 L 75,72 L 66,61 L 67,59 L 93,87 L 115,86 L 116,88 L 52,88 L -2,33 L 0,5 Z" fill="#AE6C48" transform="translate(697,422)" />
<path d="M 0,0 L 2,0 L 2,226 L -6,233 L -8,234 L -6,131 L -9,97 L -6,9 L -27,25 L -35,36 L -39,47 L -41,63 L -42,99 L -46,101 L -46,55 L -42,41 L -28,19 L -17,10 Z" fill="#C5865C" transform="translate(577,591)" />
<path d="M 0,0 L 19,16 L 21,56 L -55,56 L -9,9 Z" fill="#B77454" transform="translate(335,454)" />
<path d="M 0,0 L 23,0 L 17,7 L -76,100 L -95,91 L -1,1 Z" fill="#CF9765" transform="translate(718,516)" />
<path d="M 0,0 L 56,55 L -20,55 L -18,16 L -6,7 Z" fill="#C58E5D" transform="translate(688,455)" />
<path d="M 0,0 L 17,1 L 13,6 L -116,108 L -120,104 L -113,95 L -16,1 Z" fill="#AF6C49" transform="translate(767,516)" />
<path d="M 0,0 L 48,48 L -26,48 L -26,18 L -1,1 Z" fill="#CB9360" transform="translate(556,462)" />
<path d="M 0,0 L 60,1 L 52,3 L -23,60 L -87,119 L -98,109 L 34,4 L 18,3 L -2,6 L -95,98 L -99,105 L -103,106 L -103,103 Z" fill="#B46F4C" transform="translate(749,514)" />
<path d="M 0,0 L 64,0 L 185,121 L 183,123 L 169,107 L 63,4 L 26,4 L 67,39 L 134,88 L 193,136 L 194,134 L 198,139 L 190,146 L 162,121 L 71,50 L 17,4 L 3,3 Z" fill="#CF9660" transform="translate(143,514)" />
<path d="M 0,0 L 2,0 L 2,47 L -18,53 L -28,61 L -37,77 L -60,64 L -1,2 Z" fill="#BE7C55" transform="translate(508,254)" />
<path d="M 0,0 L 77,0 L 82,13 L 99,36 L 108,44 L 157,72 L 156,75 L 135,84 L 96,49 L 52,4 L 2,3 Z" fill="#B47253" transform="translate(281,514)" />
<path d="M 0,0 L 4,1 L 2,5 L -49,56 L 23,57 L 23,60 L 28,61 L -48,62 L 52,162 L 58,161 L 59,165 L 56,167 L 55,266 L 53,217 L 52,298 L 50,171 L 22,194 L 33,179 L 48,165 L -55,62 L -118,62 L -118,60 L -57,59 L -54,54 Z" fill="#3A2823" transform="translate(330,453)" />
<path d="M 0,0 L 2,15 L 4,13 L 4,235 L 27,220 L 28,224 L -16,255 L -16,257 L 31,305 L 46,307 L 41,307 L 41,309 L -18,309 L -18,306 L 25,306 L -21,259 L -36,268 L -38,266 L -33,260 L -1,239 Z" fill="#3A2A1E" transform="translate(579,204)" />
<path d="M 0,0 L 1,15 L -93,113 L -105,107 L -103,104 L -44,46 L -25,23 L -8,7 Z" fill="#CB925D" transform="translate(508,183)" />
<path d="M 0,0 L 4,9 L 13,115 L 5,119 L -6,35 L -8,35 L -20,47 L -21,138 L -25,139 L -25,45 L -14,37 L -8,29 L -4,20 L -1,1 Z" fill="#D4A06D" transform="translate(556,335)" />
<path d="M 0,0 L 1,107 L -14,110 L -11,107 L -7,107 L -8,14 L -16,22 L -15,111 L -24,116 L -24,31 L -33,40 L -35,39 L -34,34 L -6,5 Z" fill="#D7A877" transform="translate(368,280)" />
<path d="M 0,0 L 2,3 L 2,14 L -2,26 L -13,41 L -24,48 L -26,88 L -33,147 L -42,155 L -42,48 L -28,45 L -12,34 L -5,22 L -1,1 Z" fill="#C48158" transform="translate(556,725)" />
<path d="M 0,0 L 22,12 L 34,23 L 45,42 L 49,62 L 49,102 L 33,115 L 28,124 L 23,155 L 22,131 L 31,107 L 32,28 L 16,12 L 2,6 L 0,8 Z" fill="#BD815E" transform="translate(445,591)" />
<path d="M 0,0 L 45,0 L 84,37 L 84,46 L 79,47 L 68,39 L 59,36 L 59,34 L 53,34 L 27,20 L 0,1 Z" fill="#CC9261" transform="translate(404,517)" />
<path d="M 0,0 L 15,0 L 86,72 L 120,101 L 115,107 L 114,104 L 108,102 L 57,58 L 0,1 Z" fill="#C68B57" transform="translate(259,517)" />
<path d="M 0,0 L 6,26 L 12,35 L 24,44 L 24,71 L 20,84 L 1,84 L 17,83 L 18,65 L -27,25 L -38,28 L -5,4 Z" fill="#C99260" transform="translate(609,426)" />
<path d="M 0,0 L 1,19 L -6,23 L -2,15 L -39,53 L -127,136 L -131,135 L -131,132 L -102,102 Z" fill="#CA9160" transform="translate(508,139)" />
<path d="M 0,0 L 41,27 L 57,41 L 71,58 L 111,89 L 120,85 L 103,102 L 99,100 L 0,1 Z" fill="#C7915F" transform="translate(208,578)" />
<path d="M 0,0 L 3,2 L 4,17 L 9,30 L 17,40 L 26,46 L 26,176 L 21,176 L 11,38 L 5,35 L 0,22 L -1,2 Z" fill="#9DA189" transform="translate(467,334)" />
<path d="M 0,0 L 10,9 L 4,230 L 0,231 Z" fill="#BF8457" transform="translate(583,208)" />
<path d="M 0,0 L 4,1 L 3,102 L 11,115 L 10,52 L 12,8 L 15,8 L 16,208 L 13,208 L 11,138 L 8,120 L 1,107 L -7,99 L -16,94 L -31,91 L -32,87 L -16,89 L 0,100 L -1,71 Z" fill="#A56040" transform="translate(405,300)" />
<path d="M 0,0 L 91,0 L 90,3 L 44,4 L 5,42 L 4,57 L 2,62 L 0,62 Z" fill="#AF7350" transform="translate(531,514)" />
<path d="M 0,0 L 1,94 L -1,95 L 9,94 L 9,98 L -2,100 L -22,113 L -19,106 L -19,19 L -16,18 L -16,103 L -8,98 L -9,9 Z" fill="#D9A671" transform="translate(360,293)" />
<path d="M 0,0 L 76,0 L 75,2 L 51,3 L -42,92 L -47,91 L -41,84 L 13,29 L 42,4 L 3,4 L -2,17 L -11,30 L -26,45 L -68,71 L -75,74 L -81,74 L -81,72 L -27,40 L -18,32 L -8,18 L -2,4 Z" fill="#CF9765" transform="translate(667,514)" />
<path d="M 0,0 L 7,7 L 10,77 L 9,153 L -3,152 L 0,151 Z" fill="#D5A26D" transform="translate(517,145)" />
<path d="M 0,0 L 2,41 L 3,6 L 6,6 L 10,213 L 0,221 Z" fill="#B07549" transform="translate(583,590)" />
<path d="M 0,0 L 3,2 L -45,52 L -138,141 L -110,141 L -78,106 L 16,18 L -34,72 L -76,109 L -106,141 L -93,143 L -159,143 L -158,141 L -143,141 L -65,67 L -2,1 Z" fill="#B27A4C" transform="translate(299,367)" />
<path d="M 0,0 L 10,7 L 11,4 L 13,7 L 11,79 L -6,93 L -1,2 Z" fill="#B26F4C" transform="translate(662,644)" />
<path d="M 0,0 L 11,0 L 17,3 L 25,13 L 25,25 L 22,31 L 14,38 L 1,39 L -7,35 L -12,29 L -13,14 L -9,6 L -4,2 Z" fill="#195668" transform="translate(646,413)" />
<path d="M 0,0 L 10,0 L 18,5 L 24,13 L 24,26 L 19,34 L 13,38 L -1,39 L -9,34 L -13,28 L -14,13 L -4,2 Z" fill="#18596B" transform="translate(507,711)" />
<path d="M 0,0 L 10,0 L 18,4 L 25,14 L 25,24 L 21,32 L 15,37 L 1,39 L -7,35 L -13,27 L -13,12 L -4,2 Z" fill="#3F3071" transform="translate(367,413)" />
<path d="M 0,0 L 11,0 L 17,3 L 25,13 L 25,25 L 15,37 L 2,39 L -6,35 L -12,28 L -13,13 L -7,4 Z" fill="#1D5B6F" transform="translate(506,323)" />
<path d="M 0,0 L 3,3 L 4,86 L -12,72 L -12,10 L -2,1 Z" fill="#CD9562" transform="translate(359,646)" />
<path d="M 0,0 L 7,0 L 1,7 L -32,37 L -115,126 L -129,140 L -137,133 L -13,13 Z" fill="#C88E5C" transform="translate(818,517)" />
<path d="M 0,0 L 4,2 L 6,192 L 8,192 L 9,3 L 9,193 L -37,193 L -41,181 L -41,153 L -36,155 L -34,192 L -25,192 L -26,147 L -23,145 L -23,192 L 4,192 L 3,126 L 0,100 Z" fill="#A6633F" transform="translate(432,317)" />
<path d="M 0,0 L 1,15 L -67,83 L -71,86 L -80,82 L -80,80 L -7,9 Z" fill="#D19B67" transform="translate(508,224)" />
<path d="M 0,0 L 4,2 L 1,214 L 7,211 L -6,220 L -1,1 Z" fill="#C98C5C" transform="translate(592,217)" />
<path d="M 0,0 L 2,3 L 3,73 L -6,74 L -7,28 L -8,74 L -17,74 L -19,67 L -19,37 L -23,37 L -22,34 L -12,27 L -5,17 L -1,6 Z" fill="#BE7956" transform="translate(415,435)" />
<path d="M 0,0 L 2,1 L -83,86 L -87,85 L -94,75 L -9,8 Z" fill="#B07151" transform="translate(762,561)" />
<path d="M 0,0 L 2,60 L -31,29 L -6,5 Z" fill="#CB9562" transform="translate(346,657)" />
<path d="M 0,0 L 2,0 L 4,5 L -43,54 L -148,154 L -151,153 L -1,2 Z" fill="#D5B390" transform="translate(292,355)" />
<path d="M 0,0 L 4,1 L 2,2 L 13,13 L 64,59 L 85,81 L 131,118 L 133,120 L 128,125 L 125,120 L 64,66 L 20,31 L -8,1 Z" fill="#C78B5B" transform="translate(225,516)" />
<path d="M 0,0 L 2,0 L 2,14 L -3,87 L -9,98 L -16,103 L -8,5 Z" fill="#BF7D56" transform="translate(539,768)" />
<path d="M 0,0 L 4,1 L 9,7 L -28,45 L -15,45 L 12,20 L 11,25 L -10,45 L 16,46 L 14,10 L 18,7 L 20,47 L -43,47 L -8,8 Z" fill="#995C3F" transform="translate(336,463)" />
<path d="M 0,0 L 34,31 L 76,64 L 108,94 L 155,131 L 163,137 L 182,137 L 182,139 L 117,139 L 155,137 L 103,96 L 79,73 L 28,31 L -1,3 Z" fill="#A86941" transform="translate(701,371)" />
<path d="M 0,0 L 4,1 L 5,5 L -2,13 L -54,62 L -101,111 L -86,113 L -111,113 L -61,61 Z" fill="#BD7E5B" transform="translate(324,396)" />
<path d="M 0,0 L 12,11 L 11,172 L 8,88 L 0,4 Z" fill="#D3A678" transform="translate(567,192)" />
<path d="M 0,0 L 7,7 L 15,143 L 8,143 L 0,31 Z" fill="#D39D6A" transform="translate(471,366)" />
<path d="M 0,0 L 3,2 L 11,86 L 14,170 L 14,221 L 12,221 L 10,210 L 6,89 L 0,32 Z" fill="#B67D50" transform="translate(565,194)" />
<path d="M 0,0 L 5,0 L -46,48 L -83,88 L -155,158 L -160,156 L -84,85 L -50,45 L -3,2 Z" fill="#AB6D3F" transform="translate(864,516)" />
<path d="M 0,0 L 2,24 L -18,30 L -28,38 L -37,54 L -51,47 L -35,30 L -1,1 Z" fill="#BB7E5B" transform="translate(508,277)" />
<path d="M 0,0 L 4,2 L 4,108 L 8,179 L 8,188 L 0,188 Z" fill="#D2A375" transform="translate(445,321)" />
<path d="M 0,0 L 4,1 L 56,45 L 119,107 L 160,139 L 124,117 L 58,53 L 0,2 Z" fill="#AB6B40" transform="translate(713,360)" />
<path d="M 0,0 L 134,132 L 130,135 L -3,2 Z" fill="#36241A" transform="translate(213,516)" />
<path d="M 0,0 L 8,0 L 2,7 L -91,100 L -96,98 L -45,43 L 1,2 Z" fill="#CA976A" transform="translate(733,516)" />
<path d="M 0,0 L 2,6 L 1,54 L -2,54 L -23,28 L -22,23 L -15,15 Z" fill="#D6A571" transform="translate(323,330)" />
<path d="M 0,0 L 44,41 L 111,91 L 125,105 L 134,118 L 172,148 L 172,150 L 167,148 L 135,123 L 116,101 L 98,86 L 58,61 L 0,3 Z" fill="#B17446" transform="translate(149,518)" />
<path d="M 0,0 L 11,7 L 19,18 L 45,44 L -26,44 L -26,14 L -25,43 L 16,42 L -16,11 L 21,42 L 33,42 L -7,4 Z" fill="#977151" transform="translate(556,466)" />
<path d="M 0,0 L 3,0 L 3,157 L 0,157 L 0,115 L -2,115 L -33,148 L -35,147 L -54,166 L -56,165 L -1,109 Z" fill="#251A14" transform="translate(510,139)" />
<path d="M 0,0 L 4,1 L 49,41 L 46,57 L 42,55 L 12,19 L -4,4 Z" fill="#C98F5D" transform="translate(579,450)" />
<path d="M 0,0 L 34,32 L -4,32 L -5,6 L -2,1 Z" fill="#CB9563" transform="translate(539,477)" />
<path d="M 0,0 L 1,5 L -61,68 L -129,135 L -132,134 L -102,102 Z" fill="#D0B192" transform="translate(508,139)" />
<path d="M 0,0 L 1,221 L -2,224 L -1,5 Z" fill="#2B1C13" transform="translate(582,591)" />
<path d="M 0,0 L 28,26 L 34,25 L 35,29 L 32,31 L 31,130 L 29,81 L 28,162 L 26,35 L -2,58 L 9,43 L 24,29 L -1,4 Z" fill="#301F19" transform="translate(354,589)" />
<path d="M 0,0 L 17,16 L 16,19 L 4,10 L 0,11 L -42,56 L -55,56 L -9,9 Z" fill="#B87453" transform="translate(335,454)" />
<path d="M 0,0 L 4,2 L 5,177 L 0,188 L -3,188 L 0,173 L -1,1 Z" fill="#C08E68" transform="translate(610,235)" />
<path d="M 0,0 L 2,2 L -1,7 L -48,57 L -134,134 L -136,133 L -55,57 L -13,15 L -2,1 Z" fill="#B37A4B" transform="translate(296,359)" />
<path d="M 0,0 L 77,0 L 82,13 L 99,36 L 108,44 L 157,72 L 157,74 L 150,73 L 134,65 L 91,36 L 86,26 L 76,16 L 74,3 L 2,3 Z" fill="#BB8293" transform="translate(281,514)" />
<path d="M 0,0 L 15,186 L 10,187 L 0,68 Z" fill="#B77D4E" transform="translate(558,261)" />
<path d="M 0,0 L 1,14 L -1,12 L -17,25 L -73,81 L -89,95 L -92,94 L -5,5 Z" fill="#CC9160" transform="translate(508,204)" />
<path d="M 0,0 L 2,109 L 7,159 L 6,216 L 0,221 Z" fill="#B1865F" transform="translate(583,590)" />
<path d="M 0,0 L 96,0 L 86,14 L 3,62 L 4,53 L 16,49 L 22,43 L 71,18 L 88,7 L 91,1 L 0,1 Z" fill="#5A5F5B" transform="translate(531,513)" />
<path d="M 0,0 L 4,1 L 49,40 L 136,107 L 171,138 L 175,144 L 172,146 L 136,110 L 50,45 L 5,5 Z" fill="#B07444" transform="translate(157,517)" />
<path d="M 0,0 L 3,88 L -6,93 L -7,7 Z" fill="#D9A671" transform="translate(350,303)" />
<path d="M 0,0 L 4,1 L -24,26 L -134,142 L -136,141 L -134,137 L -36,33 L -13,12 Z" fill="#AB6D3F" transform="translate(825,517)" />
<path d="M 0,0 L 76,0 L 75,2 L 66,3 L 3,4 L -2,17 L -11,30 L -26,45 L -75,74 L -81,74 L -81,72 L -38,48 L -18,32 L -8,18 L -2,4 Z" fill="#DEC6AD" transform="translate(667,514)" />
<path d="M 0,0 L 64,0 L 185,121 L 183,123 L 169,107 L 63,4 L 3,3 Z" fill="#DAB690" transform="translate(143,514)" />
<path d="M 0,0 L 6,52 L 8,117 L 0,110 Z" fill="#AF7457" transform="translate(385,646)" />
<path d="M 0,0 L 2,0 L 4,21 L -51,76 L -56,75 L -30,43 L 0,17 L 1,12 Z" fill="#B97A5B" transform="translate(325,434)" />
<path d="M 0,0 L 96,0 L 96,64 L 12,16 L 0,3 Z M 4,1 L 15,13 L 92,57 L 94,63 L 95,1 Z" fill="#69496C" transform="translate(398,513)" />
<path d="M 0,0 L 2,1 L 2,77 L -2,223 L -5,223 L -1,57 Z" fill="#A8633C" transform="translate(463,606)" />
<path d="M 0,0 L 2,0 L 0,88 L 3,122 L 0,226 L -4,93 L -4,49 L -1,7 Z" fill="#AC683E" transform="translate(569,600)" />
<path d="M 0,0 L 64,0 L 62,3 L 1,4 L -133,136 L -135,135 L -1,1 Z" fill="#D4AD8A" transform="translate(817,514)" />
<path d="M 0,0 L 5,1 L 46,35 L 129,97 L 168,130 L 168,133 L 164,131 L 129,101 L 47,41 L 5,5 Z" fill="#B17545" transform="translate(168,517)" />
<path d="M 0,0 L 2,1 L 2,16 L -1,26 L -8,37 L -20,47 L -21,138 L -25,139 L -25,45 L -14,37 L -8,29 L -4,20 L -1,1 Z" fill="#E0CDB0" transform="translate(556,335)" />
<path d="M 0,0 L 3,3 L 0,163 L -2,211 L -4,212 L -1,25 Z" fill="#B27346" transform="translate(596,220)" />
<path d="M 0,0 L 4,93 L 3,199 L 0,197 Z" fill="#C1896B" transform="translate(445,619)" />
<path d="M 0,0 L 2,89 L 17,86 L 17,90 L 6,92 L -14,105 L -11,98 L -11,11 L -8,10 L -8,95 L 0,90 L -1,1 Z" fill="#B67F4D" transform="translate(352,301)" />
<path d="M 0,0 L 1,3 L 10,9 L 11,54 L 9,111 L 0,4 Z" fill="#D0A171" transform="translate(478,373)" />
<path d="M 0,0 L 14,12 L 10,13 L 2,6 L -1,7 L -13,18 L -13,33 L 10,54 L -20,55 L -18,16 L -6,7 Z" fill="#CC9866" transform="translate(688,455)" />
<path d="M 0,0 L 1,190 L -45,190 L -49,178 L -49,150 L -44,152 L -42,189 L -33,189 L -34,144 L -31,142 L -31,189 L 0,189 Z" fill="#8B6758" transform="translate(440,320)" />
<path d="M 0,0 L 4,1 L -6,10 L -61,54 L -130,107 L -133,103 L -2,2 Z" fill="#9B5938" transform="translate(780,517)" />
<path d="M 0,0 L 3,2 L -2,15 L 0,45 L -4,47 L -7,28 L -18,37 L -77,102 L -61,104 L -122,104 L -121,102 L -81,102 L -27,40 L -8,23 L -5,10 Z" fill="#9E6142" transform="translate(334,406)" />
<path d="M 0,0 L 60,1 L 52,3 L 2,4 L -2,6 L -95,98 L -99,105 L -103,106 L -103,103 Z" fill="#C8977C" transform="translate(749,514)" />
<path d="M 0,0 L 4,2 L 4,167 L 1,167 L -1,8 Z" fill="#B17445" transform="translate(613,610)" />
<path d="M 0,0 L 1,4 L -8,15 L -58,66 L -115,123 L -117,122 L -115,118 L -8,8 Z" fill="#AF7243" transform="translate(507,160)" />
<path d="M 0,0 L 5,0 L 0,5 L -76,62 L -136,118 L -139,118 L -137,114 L -92,71 L -7,5 Z" fill="#9B5837" transform="translate(801,516)" />
<path d="M 0,0 L 1,217 L -1,216 L -1,187 L -8,111 L -8,53 L -1,151 Z" fill="#915E44" transform="translate(440,594)" />
<path d="M 0,0 L 19,18 L 17,20 L 3,7 L 3,158 L 0,158 Z" fill="#DEBA93" transform="translate(514,138)" />
<path d="M 0,0 L -1,76 L -8,67 L -8,14 L -32,39 L -34,37 L -33,33 Z" fill="#D8A572" transform="translate(331,317)" />
<path d="M 0,0 L 17,14 L 17,27 L -2,44 L -1,20 Z" fill="#B2704D" transform="translate(686,665)" />
<path d="M 0,0 L 62,0 L 153,91 L 142,85 L 61,4 L 3,4 Z" fill="#D7AF88" transform="translate(213,514)" />
<path d="M 0,0 L 3,1 L -45,43 L -123,128 L -149,153 L -149,150 L -111,111 L -57,50 L -5,4 Z" fill="#AA6C3E" transform="translate(851,517)" />
<path d="M 0,0 L 91,0 L 90,3 L 4,3 L 4,57 L 2,62 L 0,62 Z" fill="#C89E7F" transform="translate(531,514)" />
<path d="M 0,0 L 1,3 L -20,26 L -69,74 L -94,95 L -124,126 L -127,123 L -32,33 L -3,2 Z" fill="#B07242" transform="translate(507,152)" />
<path d="M 0,0 L 2,87 L 6,38 L 5,5 L 9,7 L 10,29 L 8,78 L 2,123 L 0,124 Z" fill="#985D41" transform="translate(643,627)" />
<path d="M 0,0 L 4,4 L 4,177 L 1,183 L 0,86 Z" fill="#B07347" transform="translate(607,231)" />
<path d="M 0,0 L 64,44 L 106,81 L 103,82 L 67,52 L 19,18 L 0,1 Z" fill="#9D5C3C" transform="translate(294,527)" />
<path d="M 0,0 L 5,1 L 19,12 L 128,112 L 126,113 L 97,88 L 71,62 L 0,1 Z" fill="#AC6E40" transform="translate(240,517)" />
<path d="M 0,0 L 6,83 L 4,165 L 1,163 L 2,79 L -1,1 Z" fill="#9A5937" transform="translate(404,613)" />
<path d="M 0,0 L 2,0 L 2,4 L -23,21 L -32,31 L -37,41 L -41,63 L -42,99 L -46,101 L -46,55 L -36,29 L -17,10 Z" fill="#DCC7B3" transform="translate(577,591)" />
<path d="M 0,0 L 1,6 L -17,25 L -91,99 L -94,99 L -5,5 Z" fill="#B17445" transform="translate(508,198)" />
<path d="M 0,0 L 4,1 L -91,92 L -94,89 L -8,7 Z" fill="#AE7245" transform="translate(717,517)" />
<path d="M 0,0 L 5,66 L 3,142 L 2,148 L 0,148 Z" fill="#AD6841" transform="translate(448,671)" />
<path d="M 0,0 L 4,2 L 5,156 L 2,157 L 0,84 Z" fill="#B07444" transform="translate(621,614)" />
<path d="M 0,0 L 2,0 L 2,145 L 0,145 L -1,149 L -1,1 Z" fill="#261813" transform="translate(616,257)" />
<path d="M 0,0 L 6,26 L 12,35 L 24,44 L 24,71 L 20,84 L 1,84 L 17,83 L 19,54 L 18,45 L 11,43 L 4,36 L -3,20 L -4,3 Z" fill="#A5967E" transform="translate(609,426)" />
<path d="M 0,0 L 1,6 L -46,54 L -63,71 L -69,68 L -61,61 Z" fill="#C99C74" transform="translate(508,243)" />
<path d="M 0,0 L 2,3 L 4,43 L 2,151 L 0,150 L -1,1 Z" fill="#9B5937" transform="translate(396,617)" />
<path d="M 0,0 L 3,1 L -6,10 L -10,11 L -102,84 L -105,84 L -86,64 L -8,6 Z" fill="#9B5939" transform="translate(771,552)" />
<path d="M 0,0 L -2,150 L -6,151 L -6,105 L -1,2 Z" fill="#AD6F44" transform="translate(589,288)" />
<path d="M 0,0 L 22,12 L 34,23 L 45,42 L 48,56 L 48,101 L 45,99 L 44,56 L 37,36 L 33,29 L 16,12 L 2,6 L 0,8 Z" fill="#CFA5AE" transform="translate(445,591)" />
<path d="M 0,0 L 2,9 L 2,44 L -7,44 L -9,37 L -9,7 Z" fill="#BD7955" transform="translate(405,465)" />
<path d="M 0,0 L 21,9 L 51,26 L 50,162 L 48,28 L 2,4 L 2,1 Z" fill="#C19D7C" transform="translate(588,594)" />
<path d="M 0,0 L 4,0 L 4,2 L -43,51 L -99,105 L -105,109 L -103,105 L -1,1 Z" fill="#D9A777" transform="translate(292,358)" />
<path d="M 0,0 L 3,2 L 7,71 L 7,116 L 3,145 L 3,69 L 0,33 Z" fill="#B77C4B" transform="translate(523,153)" />
<path d="M 0,0 L 2,13 L 10,32 L 22,38 L 23,45 L -17,13 L -7,4 Z" fill="#C28F5E" transform="translate(605,433)" />
<path d="M 0,0 L 2,0 L 0,4 L -60,68 L -129,135 L -131,134 L -52,56 L -6,6 Z" fill="#B57D4B" transform="translate(303,373)" />
<path d="M 0,0 L 2,0 L 2,96 L 5,128 L 6,193 L 3,193 L 2,123 L -1,94 L -1,6 Z" fill="#B07544" transform="translate(596,601)" />
<path d="M 0,0 L 3,2 L 5,39 L 3,139 L -1,137 L 1,92 L 0,27 Z" fill="#B97F4F" transform="translate(535,165)" />
<path d="M 0,0 L 97,84 L 97,87 L 93,86 L 36,35 L 29,31 L 0,2 Z" fill="#B17346" transform="translate(256,554)" />
<path d="M 0,0 L 4,1 L 4,67 L 3,101 L -1,98 L -1,71 Z" fill="#AA6743" transform="translate(405,300)" />
<path d="M 0,0 L 3,1 L -51,50 L -91,93 L -96,97 L -98,95 L -40,34 L -5,4 Z" fill="#B17546" transform="translate(732,517)" />
<path d="M 0,0 L 4,2 L 3,122 L 0,128 Z" fill="#D3AD89" transform="translate(445,321)" />
<path d="M 0,0 L 4,1 L -35,36 L -86,88 L -89,86 L -88,84 L -46,41 L -13,11 Z" fill="#B07446" transform="translate(706,517)" />
<path d="M 0,0 L 3,0 L 3,114 L -1,103 L -2,44 Z" fill="#A76440" transform="translate(417,308)" />
<path d="M 0,0 L 3,3 L 4,86 L 0,84 L -1,71 L -1,1 Z" fill="#B27546" transform="translate(359,646)" />
<path d="M 0,0 L 48,48 L 43,47 L 11,11 L 3,5 L -2,6 L -20,18 L -21,47 L -25,47 L -25,17 L -1,1 Z" fill="#D3B394" transform="translate(556,462)" />
<path d="M 0,0 L 11,7 L 43,43 L 37,43 L 31,35 L -7,4 Z" fill="#C8905E" transform="translate(556,466)" />
<path d="M 0,0 L 5,0 L 5,59 L 2,53 L -29,34 L -16,38 L -9,44 L 0,46 L 0,1 Z" fill="#A29480" transform="translate(488,517)" />
<path d="M 0,0 L 26,1 L 25,22 L 23,24 L 2,4 Z" fill="#C58E5F" transform="translate(463,517)" />
<path d="M 0,0 L 5,0 L 55,52 L 89,81 L 86,83 L 81,80 L 0,1 Z" fill="#9D5B3B" transform="translate(328,517)" />
<path d="M 0,0 L 2,1 L 1,154 L 8,149 L 18,146 L 18,144 L 33,143 L 33,148 L 20,150 L 0,163 Z" fill="#95715F" transform="translate(618,243)" />
<path d="M 0,0 L 3,0 L 3,34 L -5,96 L -8,98 L -1,11 Z" fill="#A7633D" transform="translate(531,773)" />
<path d="M 0,0 L 1,3 L -81,82 L -87,86 L -89,84 L -8,7 Z" fill="#B17446" transform="translate(507,215)" />
<path d="M 0,0 L 1,112 L -2,111 L -2,2 Z" fill="#2D1F14" transform="translate(582,217)" />
<path d="M 0,0 L 7,77 L 7,104 L 4,103 L -1,34 L -1,2 Z" fill="#9B5A38" transform="translate(416,688)" />
<path d="M 0,0 L 4,4 L 9,71 L 9,126 L 7,127 L 6,79 L 0,11 Z" fill="#9E5B39" transform="translate(627,251)" />
<path d="M 0,0 L 4,1 L 5,5 L 3,6 L 3,4 L -19,24 L -23,25 L -30,35 L -92,96 L -94,95 L -64,64 Z" fill="#BD8F75" transform="translate(324,396)" />
<path d="M 0,0 L 24,23 L 23,26 L 7,38 L 4,6 L 0,2 Z" fill="#B57756" transform="translate(696,321)" />
<path d="M 0,0 L 0,3 L -103,106 L -106,105 L -52,49 L -2,2 Z" fill="#A66340" transform="translate(328,402)" />
<path d="M 0,0 L 1,107 L -2,107 L -2,2 Z" fill="#2F1D15" transform="translate(372,279)" />
<path d="M 0,0 L 1,2 L 4,1 L 5,4 L 17,13 L 24,32 L 25,39 L 21,64 L 17,61 L 19,35 L 16,25 L 10,15 L -3,5 L -1,1 Z" fill="#70726C" transform="translate(674,390)" />
<path d="M 0,0 L 5,5 L 3,5 L 3,106 L 0,106 Z" fill="#C69171" transform="translate(655,280)" />
<path d="M 0,0 L 2,0 L 13,71 L 13,85 L 9,87 L 0,13 Z" fill="#B77D4E" transform="translate(548,370)" />
<path d="M 0,0 L 10,1 L -30,40 L -30,30 L 0,2 Z" fill="#B1734F" transform="translate(565,516)" />
<path d="M 0,0 L 5,1 L 72,54 L 70,55 L 56,47 L 0,1 Z" fill="#B57949" transform="translate(181,517)" />
<path d="M 0,0 L 1,4 L -67,72 L -70,73 L -72,71 L -45,45 Z" fill="#B3784B" transform="translate(508,239)" />
<path d="M 0,0 L 2,1 L 2,23 L -2,92 L -6,93 L -6,81 L -1,2 Z" fill="#9A5837" transform="translate(662,644)" />
<path d="M 0,0 L 6,0 L 22,15 L 84,79 L 81,79 L 0,1 Z" fill="#9E5B39" transform="translate(313,517)" />
<path d="M 0,0 L 1,128 L -1,127 L -1,41 L -5,47 L -5,8 L 0,6 Z" fill="#A87E5A" transform="translate(380,623)" />
<path d="M 0,0 L 17,16 L 16,19 L 8,14 L 1,5 L -50,55 L -54,54 L -9,9 Z" fill="#CE9B7D" transform="translate(335,454)" />
<path d="M 0,0 L 2,0 L 1,74 L -2,74 L -2,2 Z" fill="#BB8453" transform="translate(332,321)" />
<path d="M 0,0 L 1,5 L -58,63 L -60,63 L -58,59 L -38,38 Z" fill="#CB997A" transform="translate(508,255)" />
<path d="M 0,0 L 14,12 L 10,13 L 2,6 L -13,18 L -16,54 L -19,54 L -18,16 L -6,7 Z" fill="#C9B094" transform="translate(688,455)" />
<path d="M 0,0 L 91,0 L 91,3 L 1,3 Z" fill="#E0BB91" transform="translate(402,514)" />
<path d="M 0,0 L 37,31 L 26,32 L 0,9 Z" fill="#CC9663" transform="translate(674,477)" />
<path d="M 0,0 L 5,5 L -35,46 L -39,45 L -4,5 Z" fill="#B77452" transform="translate(338,463)" />
<path d="M 0,0 L 1,94 L -1,94 L -2,82 L -2,2 Z" fill="#BB8451" transform="translate(360,293)" />
<path d="M 0,0 L 2,0 L 2,14 L -5,93 L -6,77 L -1,1 Z" fill="#A8653E" transform="translate(539,768)" />
<path d="M 0,0 L 1,5 L -20,21 L -53,52 L -59,55 L -61,59 L -65,61 L -65,58 L -12,10 Z" fill="#DBB593" transform="translate(379,624)" />
<path d="M 0,0 L 2,1 L -23,27 L -91,94 L -94,93 L -88,86 L -65,65 Z" fill="#E0B387" transform="translate(470,180)" />
<path d="M 0,0 L 7,51 L 6,116 L 0,13 Z" fill="#9D5A38" transform="translate(387,647)" />
<path d="M 0,0 L 2,60 L -3,57 L -6,5 Z" fill="#CD9563" transform="translate(346,657)" />
<path d="M 0,0 L 4,2 L 2,71 L -2,74 L -2,44 Z" fill="#975637" transform="translate(671,652)" />
<path d="M 0,0 L 2,3 L 5,41 L 5,96 L 3,93 L -1,1 Z" fill="#9C5A37" transform="translate(421,604)" />
<path d="M 0,0 L 3,1 L 3,128 L 0,128 L 1,2 Z" fill="#81A3A2" transform="translate(490,381)" />
<path d="M 0,0 L 2,1 L 1,116 L 3,116 L 0,185 Z" fill="#AB856B" transform="translate(583,208)" />
<path d="M 0,0 L 3,2 L 6,33 L 6,86 L 4,87 L 2,52 Z" fill="#BB8250" transform="translate(547,177)" />
<path d="M 0,0 L 4,1 L 18,13 L 52,54 L 0,3 Z" fill="#AD6F44" transform="translate(572,454)" />
<path d="M 0,0 L 2,0 L 3,4 L -1,5 L -64,70 L -66,70 L -65,66 L -1,2 Z" fill="#DFC09F" transform="translate(292,355)" />
<path d="M 0,0 L 4,1 L 4,5 L -16,11 L -26,19 L -35,35 L -41,33 L -35,21 L -10,2 Z" fill="#5E7B7F" transform="translate(506,296)" />
<path d="M 0,0 L 2,0 L 3,86 L 0,87 L -1,1 Z" fill="#BA8050" transform="translate(342,311)" />
<path d="M 0,0 L 1,40 L -15,53 L -20,62 L -24,93 L -26,88 L -26,69 L -18,47 L -4,37 L -1,37 Z" fill="#556D71" transform="translate(493,653)" />
<path d="M 0,0 L 2,0 L 2,66 L -2,64 L -2,2 Z" fill="#AF7345" transform="translate(349,654)" />
<path d="M 0,0 L 1,30 L -15,15 L -6,5 Z" fill="#CB9564" transform="translate(330,671)" />
<path d="M 0,0 L 2,3 L 2,14 L -2,26 L -13,41 L -31,51 L -42,52 L -42,48 L -28,45 L -12,34 L -5,22 L -1,1 Z" fill="#D8B798" transform="translate(556,725)" />
<path d="M 0,0 L 13,1 L 23,5 L 36,17 L 43,31 L 40,50 L 39,36 L 28,16 L 9,5 L 0,4 Z" fill="#868C7D" transform="translate(514,297)" />
<path d="M 0,0 L 1,90 L -3,91 L -1,58 L -2,1 Z" fill="#DAC2A1" transform="translate(534,383)" />
<path d="M 0,0 L 4,1 L -81,83 L -81,80 L -54,52 L -1,1 Z" fill="#AE7444" transform="translate(692,517)" />
<path d="M 0,0 L 1,2 L -6,11 L -79,82 L -81,81 L -11,11 Z" fill="#B27646" transform="translate(507,223)" />
<path d="M 0,0 L 2,76 L -3,87 L -6,87 L -3,72 L -1,24 Z" fill="#BF9370" transform="translate(613,336)" />
<path d="M 0,0 L 4,1 L 4,54 L 2,59 L 0,59 Z" fill="#A29B96" transform="translate(531,517)" />
<path d="M 0,0 L 0,3 L -31,31 L -57,62 L -59,62 L -57,58 L -49,47 L -12,9 Z" fill="#A4603D" transform="translate(326,446)" />
<path d="M 0,0 L 3,1 L 3,4 L 1,4 L 0,216 Z" fill="#C69E7A" transform="translate(584,591)" />
<path d="M 0,0 L 2,0 L 2,43 L 0,24 L -50,68 L -54,67 L 0,20 Z" fill="#9D6444" transform="translate(508,254)" />
<path d="M 0,0 L 1,94 L -2,64 L -1,4 Z" fill="#AB6742" transform="translate(426,345)" />
<path d="M 0,0 L 3,79 L 1,128 L -2,128 L -1,90 Z" fill="#B16C44" transform="translate(460,701)" />
<path d="M 0,0 L 7,21 L 7,66 L 4,64 L 3,21 L -3,3 Z" fill="#7F969B" transform="translate(486,626)" />
<path d="M 0,0 L 73,0 L 74,3 L 2,3 Z" fill="#CA977B" transform="translate(281,514)" />
<path d="M 0,0 L 30,26 L 39,42 L 1,5 Z" fill="#A77554" transform="translate(571,467)" />
<path d="M 0,0 L 3,4 L 3,60 L -1,61 L -1,15 Z" fill="#A67453" transform="translate(584,378)" />
<path d="M 0,0 L 2,2 L -1,54 L -5,56 L -5,10 L -3,9 Z" fill="#C9AE91" transform="translate(536,636)" />
<path d="M 0,0 L 11,0 L 34,21 L 45,26 L 46,29 L 40,27 L 4,5 Z" fill="#CC906F" transform="translate(404,517)" />
<path d="M 0,0 L 2,0 L 1,79 L -2,82 L -2,28 Z" fill="#AC6941" transform="translate(476,619)" />
<path d="M 0,0 L 4,0 L 17,26 L 29,40 L 24,41 L 18,36 L 13,26 L 3,16 Z" fill="#AE7283" transform="translate(354,514)" />
<path d="M 0,0 L 12,4 L 15,12 L 17,12 L 18,16 L 21,16 L 26,31 L 23,45 L 20,28 L 13,14 L -1,2 Z" fill="#817C6D" transform="translate(532,690)" />
<path d="M 0,0 L 0,3 L -71,71 L -62,59 L -14,12 Z" fill="#AC6F3F" transform="translate(829,526)" />
<path d="M 0,0 L 72,0 L 71,2 L 62,3 L -1,3 Z" fill="#DEB793" transform="translate(671,514)" />
<path d="M 0,0 L 10,1 L 48,26 L 47,29 L 0,1 Z" fill="#80498A" transform="translate(444,547)" />
<path d="M 0,0 L 4,2 L 6,48 L 5,72 L 1,33 Z" fill="#AA6741" transform="translate(386,288)" />
<path d="M 0,0 L 46,42 L 47,48 L 60,60 L 58,61 L 0,3 Z" fill="#9F7556" transform="translate(149,518)" />
<path d="M 0,0 L 1,5 L -5,11 L -8,11 L -10,16 L -33,40 L -35,39 L -34,34 L -6,5 Z" fill="#E8BE91" transform="translate(368,280)" />
<path d="M 0,0 L 31,30 L 32,37 L -1,5 Z" fill="#37251D" transform="translate(705,465)" />
<path d="M 0,0 L 1,8 L 3,8 L 3,66 L 0,69 Z" fill="#2C1A1B" transform="translate(441,592)" />
<path d="M -2,2 L -1,5 L -15,19 L -58,59 L -61,61 L -59,57 L -3,3 Z" fill="#A5623F" transform="translate(330,409)" />
<path d="M 0,0 L 8,0 L 24,6 L 39,21 L 40,31 L 31,18 L 22,10 L 14,6 L 1,4 Z" fill="#7F4072" transform="translate(373,387)" />
<path d="M 0,0 L 2,1 L -7,7 L -54,33 L -52,27 L -41,23 L -30,14 L -8,3 Z" fill="#577178" transform="translate(587,542)" />
<path d="M 0,0 L 5,1 L 58,54 L 57,57 L 49,50 L 0,1 Z" fill="#AD6F3F" transform="translate(259,517)" />
<path d="M 0,0 L 1,27 L -2,39 L -22,40 L -6,39 L -5,8 L -3,2 L 0,2 Z" fill="#698585" transform="translate(632,470)" />
<path d="M 0,0 L 3,2 L -2,15 L 0,45 L -4,47 L -7,36 L -8,23 L -5,10 Z" fill="#914F80" transform="translate(334,406)" />
<path d="M 0,0 L 9,15 L 17,23 L 39,32 L 38,35 L 27,33 L 12,25 L 5,18 L 0,7 Z" fill="#889794" transform="translate(470,742)" />
<path d="M 0,0 L 61,0 L 60,3 L -1,3 Z" fill="#241912" transform="translate(669,510)" />
<path d="M 0,0 L 6,1 L 27,19 L 29,23 L 39,27 L 40,34 L 0,2 Z" fill="#AF7549" transform="translate(588,444)" />
<path d="M 0,0 L 1,26 L -8,51 L -24,68 L -57,87 L -59,85 L -28,68 L -10,50 L -2,29 L -1,3 Z" fill="#0A6E80" transform="translate(646,472)" />
<path d="M 0,0 L 2,90 L -1,92 L -1,7 Z" fill="#AD703F" transform="translate(608,696)" />
<path d="M 0,0 L 60,0 L 59,3 L 1,3 Z" fill="#251913" transform="translate(821,510)" />
<path d="M 0,0 L 20,18 L 17,18 L 11,11 L 5,9 L 4,5 L -2,7 L -32,32 L -32,29 L -10,9 Z" fill="#D7AC87" transform="translate(722,348)" />
<path d="M 0,0 L 5,2 L 47,40 L 45,41 L 37,36 L 0,1 Z" fill="#B2764C" transform="translate(438,523)" />
<path d="M 0,0 L 2,0 L 0,4 L -36,45 L -42,46 L -40,42 L -8,8 Z" fill="#9F5C3C" transform="translate(336,463)" />
<path d="M 0,0 L -1,7 L -32,39 L -34,37 L -33,33 Z" fill="#E5C29D" transform="translate(331,317)" />
<path d="M 0,0 L 48,24 L 51,26 L 50,30 L 2,4 L 2,1 Z" fill="#D9B492" transform="translate(588,594)" />
<path d="M 0,0 L 3,2 L 6,45 L 6,59 L 3,60 L 1,30 Z" fill="#A25D3C" transform="translate(685,310)" />
<path d="M 0,0 L 5,38 L 5,69 L 2,70 L 0,22 Z" fill="#AC6940" transform="translate(559,762)" />
<path d="M 0,0 L 3,0 L 3,59 L -1,51 Z" fill="#7A918D" transform="translate(490,517)" />
<path d="M 0,0 L 2,0 L 2,24 L -1,24 L -9,14 L -8,9 L -1,1 Z" fill="#BB8656" transform="translate(309,344)" />
<path d="M 0,0 L 4,1 L -31,36 L -38,42 L -40,42 L -39,38 L -11,10 Z" fill="#9B5C3C" transform="translate(575,517)" />
<path d="M 0,0 L 1,91 L -2,54 L -1,2 Z" fill="#AD7141" transform="translate(605,606)" />
<path d="M 0,0 L 2,0 L 2,12 L -2,77 L -4,80 L -2,16 Z" fill="#A8633C" transform="translate(485,769)" />
<path d="M 0,0 L 3,2 L 4,17 L 14,37 L 9,38 L 5,35 L 0,22 L -1,2 Z" fill="#8E9F91" transform="translate(467,334)" />
<path d="M 0,0 L 2,6 L 1,54 L -2,54 L -4,50 L -2,50 L -1,1 Z" fill="#BB8555" transform="translate(323,330)" />
<path d="M 0,0 L 52,0 L 52,3 L 0,2 Z" fill="#221614" transform="translate(222,510)" />
<path d="M 0,0 L 12,8 L 53,48 L 53,50 L 49,48 L 35,36 L 0,1 Z" fill="#9F5D3B" transform="translate(692,405)" />
<path d="M 0,0 L 0,3 L -34,39 L -42,47 L -47,44 L -20,20 Z" fill="#AC6E40" transform="translate(739,616)" />
<path d="M 0,0 L 5,1 L 14,8 L 43,37 L 39,36 L 0,1 Z" fill="#B07246" transform="translate(549,471)" />
<path d="M 0,0 L 2,0 L 2,53 L 1,66 L -1,68 L -1,33 Z" fill="#AB6741" transform="translate(453,600)" />
<path d="M 0,0 L 4,1 L 49,41 L 49,46 L 0,1 Z" fill="#AE7346" transform="translate(579,450)" />
<path d="M 0,0 L 5,4 L 8,37 L 3,40 Z" fill="#A15F3E" transform="translate(696,323)" />
<path d="M 0,0 L 2,0 L 2,27 L -1,61 L -1,4 Z" fill="#A35F3A" transform="translate(502,776)" />
<path d="M 0,0 L 4,15 L 4,41 L -39,41 L 1,39 L 0,15 Z" fill="#AA7D58" transform="translate(484,469)" />
<path d="M 0,0 L 4,1 L 2,69 L 0,71 Z" fill="#B5866B" transform="translate(514,777)" />
<path d="M 0,0 L 5,2 L 26,23 L 70,22 L 70,24 L -1,24 L 23,22 L 0,2 Z" fill="#A07551" transform="translate(674,486)" />
<path d="M 0,0 L 2,0 L 4,40 L 0,40 L -2,3 Z" fill="#9A5182" transform="translate(352,470)" />
<path d="M 0,0 L 5,1 L 42,37 L 41,40 L 34,34 L 0,1 Z" fill="#AF7245" transform="translate(446,517)" />
<path d="M 0,0 L 49,0 L 49,3 L 0,3 Z" fill="#281719" transform="translate(304,510)" />
<path d="M 0,0 L 2,10 L -3,22 L -10,31 L -18,37 L -23,37 L -22,34 L -12,27 L -5,17 L -1,6 Z" fill="#D79DA1" transform="translate(415,435)" />
<path d="M 0,0 L 2,62 L 0,62 L -1,58 L -1,1 Z" fill="#A6623B" transform="translate(467,776)" />
<path d="M 0,0 L 27,28 L 49,27 L 50,29 L -14,29 L 24,27 L 0,2 Z" fill="#8F5B40" transform="translate(763,481)" />
<path d="M 0,0 L 29,24 L 27,28 L 21,33 L 20,21 L -1,1 Z" fill="#C29172" transform="translate(682,658)" />
<path d="M 0,0 L 3,15 L 4,67 L 0,69 Z" fill="#A66B3D" transform="translate(589,736)" />
<path d="M 0,0 L 2,3 L 1,47 L -1,47 L -2,2 Z" fill="#A66241" transform="translate(408,462)" />
<path d="M 0,0 L 4,26 L 3,58 L 1,58 L 0,31 Z" fill="#B07445" transform="translate(373,687)" />
<path d="M 0,0 L 2,1 L -4,7 L -2,41 L -4,76 L -5,3 Z" fill="#D3C9B1" transform="translate(536,377)" />
<path d="M 0,0 L 3,2 L 2,52 L -1,54 L -1,3 Z" fill="#BA8455" transform="translate(449,323)" />
<path d="M 0,0 L 3,2 L 2,42 L -2,44 L -1,20 Z" fill="#9C5A3A" transform="translate(686,665)" />
<path d="M 0,0 L 3,1 L -2,5 L -24,16 L -37,26 L -41,25 L -42,28 L -46,28 L -45,25 L -34,21 L -28,15 L -6,3 Z" fill="#837060" transform="translate(581,541)" />
<path d="M 0,0 L 2,1 L -21,26 L -32,37 L -38,38 Z" fill="#A4623F" transform="translate(277,469)" />
<path d="M 0,0 L 1,54 L -2,54 L -1,14 Z" fill="#B47759" transform="translate(649,332)" />
<path d="M 0,0 L 2,3 L 2,62 L -1,63 Z" fill="#9C5837" transform="translate(628,329)" />
<path d="M 0,0 L 43,0 L 42,3 L 0,2 Z" fill="#251C18" transform="translate(447,510)" />
<path d="M 0,0 L 2,1 L -37,23 L -50,33 L -64,51 L -65,48 L -57,37 L -45,25 L -9,6 L -9,4 Z" fill="#11748D" transform="translate(585,559)" />
<path d="M 0,0 L 6,0 L 6,4 L -5,6 L -23,19 L -25,19 L -24,14 L -7,2 Z" fill="#83447B" transform="translate(363,387)" />
<path d="M 0,0 L 2,1 L 2,37 L 1,60 L -1,60 L -1,26 Z" fill="#AC6A45" transform="translate(377,282)" />
<path d="M 0,0 L 3,24 L 3,57 L 0,57 Z" fill="#A96B43" transform="translate(575,760)" />
<path d="M 0,0 L 6,13 L 2,38 L -2,35 L 0,25 L -1,1 Z" fill="#8D897F" transform="translate(693,416)" />
<path d="M 0,0 L 42,41 L 37,39 L 0,5 Z" fill="#9E5D39" transform="translate(697,442)" />
<path d="M 0,0 L 2,0 L 1,5 L -38,40 L -40,39 L -4,4 Z" fill="#B57D4C" transform="translate(309,380)" />
<path d="M 0,0 L 5,1 L 33,25 L 31,26 L 22,21 L 1,3 Z" fill="#B6794E" transform="translate(415,517)" />
<path d="M 0,0 L 30,18 L 31,22 L 4,6 L 2,6 L 0,22 Z" fill="#C09274" transform="translate(374,277)" />
<path d="M 0,0 L 1,98 L -2,95 L -1,22 Z" fill="#0A6782" transform="translate(506,517)" />
<path d="M 0,0 L 14,12 L 10,13 L 2,6 L -15,18 L -14,13 L -5,6 Z" fill="#E0C4A7" transform="translate(688,455)" />
<path d="M 0,0 L 2,0 L 2,4 L -23,21 L -27,23 L -21,13 L -2,1 Z" fill="#E0C6AD" transform="translate(577,591)" />
<path d="M 0,0 L 1,5 L -12,7 L -22,12 L -31,20 L -32,12 L -8,2 Z" fill="#586B6D" transform="translate(650,386)" />
<path d="M 0,0 L 4,2 L 3,56 L 1,57 Z" fill="#E3B890" transform="translate(445,321)" />
<path d="M 0,0 L 2,1 L -34,35 L -36,33 L -10,7 Z" fill="#AF7A4C" transform="translate(636,561)" />
<path d="M 0,0 L 6,14 L 6,57 L -8,67 L 4,55 L 4,27 L 0,5 Z" fill="#9E8A80" transform="translate(484,633)" />
<path d="M 0,0 L 5,29 L 5,49 L 2,50 L 0,14 Z" fill="#B37A4B" transform="translate(541,416)" />
<path d="M 0,0 L 0,3 L -18,23 L -44,48 L -47,47 Z" fill="#DBBB9E" transform="translate(188,461)" />
<path d="M 0,0 L 25,22 L 37,36 L 44,39 L 43,43 L 36,37 L 0,1 Z" fill="#AF8162" transform="translate(248,549)" />
<path d="M 0,0 L 4,28 L 1,27 L -3,20 L -4,3 Z" fill="#6C8685" transform="translate(609,426)" />
<path d="M 0,0 L 2,0 L 1,4 L -28,24 L -33,24 L -28,19 Z" fill="#D0AD8C" transform="translate(604,430)" />
<path d="M 0,0 L 2,2 L 1,6 L -19,26 L -20,23 L -18,23 L -17,18 L -5,5 Z" fill="#BC9578" transform="translate(295,414)" />
<path d="M 0,0 L 38,32 L 35,33 L 0,3 Z" fill="#AB7142" transform="translate(675,475)" />
<path d="M 0,0 L 4,0 L -5,22 L -9,26 L -13,25 L -1,1 Z" fill="#D4C0A8" transform="translate(667,514)" />
<path d="M 0,0 L 1,48 L -1,50 L -2,48 L -1,16 Z" fill="#AC6B40" transform="translate(575,647)" />
<path d="M 0,0 L 4,1 L -25,30 L -27,28 L -13,13 Z" fill="#9D5F3D" transform="translate(562,517)" />
<path d="M 0,0 L 0,43 L -2,47 L -3,21 L -1,1 Z" fill="#A4633E" transform="translate(507,828)" />
<path d="M 0,0 L 2,3 L 3,19 L 3,50 L 1,49 L 0,29 Z" fill="#B27847" transform="translate(340,663)" />
<path d="M 0,0 L 4,1 L 4,52 L 2,19 L 0,20 Z" fill="#A7988C" transform="translate(531,517)" />
<path d="M 0,0 L 3,1 L 3,4 L 1,4 L 0,98 Z" fill="#CBA17F" transform="translate(584,591)" />
<path d="M 0,0 L 3,0 L 3,44 L 0,23 Z" fill="#9E664C" transform="translate(437,595)" />
<path d="M 0,0 L 4,1 L -22,22 L -27,29 L -30,28 L -10,9 Z" fill="#995939" transform="translate(600,517)" />
<path d="M 0,0 L 15,9 L 31,27 L 0,2 Z" fill="#9E5B3F" transform="translate(390,564)" />
<path d="M 0,0 L 11,0 L -2,14 L -6,16 L -3,7 Z" fill="#C89665" transform="translate(670,517)" />
<path d="M 0,0 L 3,0 L 3,2 L -37,41 L -39,40 L -9,9 Z" fill="#AD816B" transform="translate(269,451)" />
<path d="M 0,0 L 3,41 L -1,33 L -1,2 Z" fill="#BB8453" transform="translate(547,273)" />
<path d="M 0,0 L 1,49 L -3,45 L -1,3 Z" fill="#B27C5E" transform="translate(508,830)" />
<path d="M 0,0 L 4,0 L 4,27 L 0,25 Z" fill="#A86B84" transform="translate(392,472)" />
<path d="M 0,0 L 4,1 L 4,5 L 0,4 L 3,4 L 3,2 L -8,4 L -18,9 L -34,23 L -36,30 L -41,32 L -32,18 L -10,2 Z" fill="#6D766D" transform="translate(506,296)" />
<path d="M 0,0 L 3,1 L -3,8 L -21,26 L -24,25 L -18,18 Z" fill="#E1C09D" transform="translate(400,248)" />
<path d="M 0,0 L 34,0 L 32,3 L 0,3 Z" fill="#281F18" transform="translate(561,510)" />
<path d="M 0,0 L 17,16 L 16,19 L 8,14 L 1,5 L -9,12 L -11,11 Z" fill="#C48F9A" transform="translate(335,454)" />
<path d="M 0,0 L 13,1 L 19,4 L 25,13 L 9,5 L 0,4 Z" fill="#798B82" transform="translate(514,297)" />
<path d="M 0,0 L 1,61 L -2,22 L -1,7 Z" fill="#B38161" transform="translate(578,756)" />
<path d="M 0,0 L 2,0 L 3,15 L 3,36 L -3,36 L 0,35 Z" fill="#A66341" transform="translate(384,352)" />
<path d="M 0,0 L 5,1 L 18,11 L 30,23 L 27,23 L 4,4 Z" fill="#B07646" transform="translate(195,517)" />
<path d="M 0,0 L 2,0 L 2,38 L -1,44 L -1,6 Z" fill="#B97E4D" transform="translate(596,601)" />
<path d="M 0,0 L 33,0 L 30,3 L 2,3 Z" fill="#BF896A" transform="translate(281,514)" />
<path d="M 0,0 L 5,2 L 25,21 L 23,24 L 2,4 Z" fill="#AF7549" transform="translate(463,517)" />
<path d="M 0,0 L 25,10 L 24,13 L 13,11 L 3,6 L 3,3 L -1,1 Z" fill="#C8AF96" transform="translate(484,764)" />
<path d="M 0,0 L 3,40 L 3,50 L 0,49 Z" fill="#975837" transform="translate(413,735)" />
<path d="M 0,0 L 2,1 L -2,32 L -4,27 L -4,8 L -1,1 Z" fill="#627D7F" transform="translate(471,714)" />
<path d="M 0,0 L 10,7 L 17,26 L 16,28 L 13,27 L 12,21 L 10,22 L 8,16 L 8,10 L 2,4 Z" fill="#827B70" transform="translate(681,396)" />
<path d="M 0,0 L 1,30 L -2,26 L -2,2 Z" fill="#AE7244" transform="translate(330,671)" />
<path d="M 0,0 L 9,5 L 20,18 L 16,18 L 0,2 Z" fill="#C49974" transform="translate(359,601)" />
<path d="M 0,0 L 6,0 L 22,12 L 21,15 L 0,2 Z" fill="#7B4E95" transform="translate(470,561)" />
<path d="M 0,0 L 2,1 L 2,16 L -3,26 L -6,27 L -1,1 Z" fill="#D3C8B3" transform="translate(556,335)" />
<path d="M 0,0 L 2,1 L -6,8 L -22,11 L -22,7 L -8,4 Z" fill="#D1B79B" transform="translate(536,766)" />
<path d="M 0,0 L 2,33 L 0,36 L -1,27 L -1,3 Z" fill="#A9663D" transform="translate(555,644)" />
<path d="M 0,0 L 16,14 L 15,17 L 11,15 L 2,8 L 0,3 Z" fill="#C79F7A" transform="translate(327,635)" />
<path d="M 0,0 L 5,24 L 1,26 L -2,6 Z" fill="#995488" transform="translate(329,427)" />
<path d="M 0,0 L 31,0 L 27,2 L 0,3 Z" fill="#CEAA8E" transform="translate(531,514)" />
<path d="M 0,0 L 6,16 L 6,33 L 1,11 Z" fill="#A3657F" transform="translate(412,409)" />
<path d="M 0,0 L 1,66 L 4,66 L 0,70 Z" fill="#C28A5D" transform="translate(617,707)" />
<path d="M 0,0 L 6,15 L 6,22 L 4,20 L 2,29 L -1,6 Z" fill="#7E8982" transform="translate(552,706)" />
<path d="M 0,0 L 2,3 L 2,14 L -7,31 L -10,31 L -4,19 L -1,1 Z" fill="#BBAF9C" transform="translate(556,725)" />
<path d="M 0,0 L 3,44 L 0,46 Z" fill="#B6B3A3" transform="translate(531,646)" />
<path d="M 0,0 L 2,1 L -11,14 L -19,10 L -3,2 Z" fill="#B38256" transform="translate(607,579)" />
<path d="M 0,0 L 2,0 L 2,33 L 0,29 L -1,1 Z" fill="#B57A49" transform="translate(369,637)" />
<path d="M 0,0 L 1,54 L -3,46 L -1,35 Z" fill="#7B98A4" transform="translate(492,522)" />
<path d="M 0,0 L 2,1 L -6,6 L -7,42 L -10,53 L -8,3 Z" fill="#097280" transform="translate(665,458)" />
<path d="M 0,0 L 1,17 L -6,11 L -5,6 Z" fill="#CDA073" transform="translate(306,347)" />
<path d="M 0,0 L 0,50 L -1,2 Z" fill="#B77C4A" transform="translate(605,606)" />
<path d="M 0,0 L 1,49 L -14,52 L -1,45 Z" fill="#CFB093" transform="translate(368,338)" />
<path d="M 0,0 L 2,0 L 0,36 L -1,1 Z" fill="#AA6842" transform="translate(518,777)" />
<path d="M 0,0 L 3,0 L 7,9 L 4,28 L 3,14 L 0,6 Z" fill="#ADA188" transform="translate(550,319)" />
<path d="M 0,0 L 2,26 L 5,29 L 7,39 L 3,39 L 0,28 Z" fill="#764B75" transform="translate(391,470)" />
<path d="M 0,0 L 26,0 L 24,3 L 3,3 Z" fill="#D8B28B" transform="translate(143,514)" />
<path d="M 0,0 L 20,23 L -2,3 Z" fill="#AA8065" transform="translate(691,378)" />
<path d="M 0,0 L 2,0 L 1,4 L -10,10 L -18,11 L -14,7 Z" fill="#C1947B" transform="translate(439,591)" />
<path d="M 0,0 L 12,1 L 12,10 L 0,1 Z" fill="#C89B70" transform="translate(477,517)" />
<path d="M 0,0 L 2,55 L -1,57 Z" fill="#B77B48" transform="translate(608,731)" />
<path d="M 0,0 L 19,17 L 19,19 L 14,18 L 0,3 Z" fill="#CEAB8D" transform="translate(585,491)" />
<path d="M 0,0 L 1,5 L -5,11 L -9,12 L -16,19 L -16,16 L -6,5 Z" fill="#D9BD9D" transform="translate(368,280)" />
<path d="M 0,0 L 19,18 L 17,20 L 12,14 L 9,14 L 4,6 L 2,5 L 2,8 L 0,8 Z" fill="#CEAD88" transform="translate(514,138)" />
<path d="M 0,0 L 2,0 L 1,4 L -15,13 L -16,9 L -6,3 Z" fill="#BB8A6F" transform="translate(401,611)" />
<path d="M 0,0 L 0,36 L -2,35 L -1,5 Z" fill="#2D211A" transform="translate(582,591)" />
<path d="M 0,0 L 2,0 L 0,4 L -21,25 L -22,22 L -10,10 Z" fill="#3B271B" transform="translate(752,576)" />
<path d="M 0,0 L 2,38 L -1,38 L -1,12 Z" fill="#AA6841" transform="translate(551,805)" />
<path d="M 0,0 L 12,10 L 0,10 Z" fill="#C89A6F" transform="translate(535,499)" />
<path d="M 0,0 L 22,18 L 19,18 L 0,3 Z" fill="#AD7547" transform="translate(535,484)" />
<path d="M 0,0 L -2,35 L -3,2 Z" fill="#B1A99D" transform="translate(673,469)" />
<path d="M 0,0 L 4,3 L 4,16 L 0,19 Z" fill="#985A3B" transform="translate(699,676)" />
<path d="M 0,0 L 3,1 L 4,5 L 3,30 L 1,31 L 1,8 Z" fill="#A4615A" transform="translate(416,417)" />
<path d="M 0,0 L 2,43 L 4,34 L 4,45 L 0,46 Z" fill="#C18859" transform="translate(630,716)" />
<path d="M 0,0 L 16,13 L 25,9 L 18,17 L 0,1 Z" fill="#B68968" transform="translate(293,663)" />
<path d="M 0,0 L 8,0 L 18,4 L 14,6 L 1,4 Z" fill="#67366A" transform="translate(373,387)" />
<path d="M 0,0 L 3,3 L -15,17 L -15,14 L -8,7 Z" fill="#DDB591" transform="translate(329,668)" />
<path d="M 0,0 L 2,0 L 2,32 L 0,28 L -1,2 Z" fill="#95569E" transform="translate(352,470)" />
<path d="M 0,0 L 2,46 L -1,46 Z" fill="#A86C3A" transform="translate(600,748)" />
<path d="M 0,0 L 4,1 L -8,14 L -15,18 L -1,2 Z" fill="#995C3B" transform="translate(550,517)" />
<path d="M 0,0 L 5,0 L -7,7 L -14,15 L -18,25 L -19,22 L -15,11 L -7,4 Z" fill="#116E7F" transform="translate(501,313)" />
<path d="M 0,0 L 0,26 L -4,23 L -2,13 Z" fill="#A79282" transform="translate(695,428)" />
<path d="M 0,0 L 5,1 L 2,3 L -19,11 L -22,11 L -19,7 L -9,4 L -9,2 Z" fill="#6F695C" transform="translate(645,385)" />
<path d="M 0,0 L 28,0 L 28,3 L 0,1 Z" fill="#D2C0A2" transform="translate(465,514)" />
<path d="M 0,0 L 1,3 L -11,14 L -18,20 L -20,19 L -7,6 Z" fill="#A56243" transform="translate(349,474)" />
<path d="M 0,0 L 1,4 L -14,18 L -16,18 L -14,14 Z" fill="#CE9F83" transform="translate(464,300)" />
<path d="M 0,0 L 2,3 L 4,30 L 0,30 Z" fill="#BAB7AB" transform="translate(531,479)" />
<path d="M 0,0 L 8,18 L 7,20 L 4,19 L 0,12 Z" fill="#7E928D" transform="translate(606,434)" />
<path d="M 0,0 L 2,0 L 1,7 L -3,16 L -6,16 L -4,7 Z" fill="#6F7C75" transform="translate(613,407)" />
<path d="M 0,0 L 1,3 L -9,16 L -15,18 L -13,14 Z" fill="#BC8E68" transform="translate(318,391)" />
<path d="M 0,0 L 7,1 L 15,7 L 14,24 L 13,8 L 0,1 Z" fill="#23A0AB" transform="translate(492,364)" />
<path d="M 0,0 L 2,2 L -16,20 L -18,18 L -14,14 Z" fill="#34201A" transform="translate(719,541)" />
<path d="M 0,0 L 2,1 L -12,12 L -23,14 L -20,11 Z" fill="#606762" transform="translate(602,531)" />
<path d="M 0,0 L 1,26 L -2,17 L -2,1 Z" fill="#C0AB92" transform="translate(534,481)" />
<path d="M 0,0 L 1,22 L -2,22 L -2,7 Z" fill="#AD734D" transform="translate(577,795)" />
<path d="M 0,0 L 10,5 L 14,12 L 13,14 L -1,2 Z" fill="#6F7D77" transform="translate(532,690)" />
<path d="M 0,0 L 16,0 L 14,3 L -10,3 L -11,1 Z" fill="#D6A77B" transform="translate(865,514)" />
<path d="M 0,0 L 3,1 L -1,19 L -18,18 L -2,18 Z" fill="#786D5F" transform="translate(628,491)" />
<path d="M 0,0 L 20,18 L 17,18 L 11,11 L 5,9 L 4,5 L -2,2 Z" fill="#C4A180" transform="translate(722,348)" />
<path d="M 0,0 L 25,22 L 24,25 L 0,1 Z" fill="#9F765B" transform="translate(248,549)" />
<path d="M 0,0 L 2,2 L -14,11 L -20,22 L -21,19 L -17,11 L -3,1 Z" fill="#0F6D7C" transform="translate(644,402)" />
<path d="M 0,0 L 1,2 L -3,8 L -9,12 L -23,13 L -28,10 L -14,11 L -7,8 Z" fill="#0E8492" transform="translate(529,737)" />
<path d="M 0,0 L 2,1 L -4,6 L -12,7 L -13,10 L -17,10 L -16,7 L -8,3 Z" fill="#666E6A" transform="translate(552,559)" />
<path d="M 0,0 L 13,4 L 23,13 L 0,1 Z" fill="#C1858C" transform="translate(459,551)" />
<path d="M 0,0 L 18,10 L 19,13 L -3,2 Z" fill="#B87978" transform="translate(431,533)" />
<path d="M 0,0 L 3,0 L 4,33 L 2,32 L 2,1 Z" fill="#B8764E" transform="translate(532,772)" />
<path d="M 0,0 L 2,1 L -21,24 L -23,23 L -9,9 Z" fill="#B98A74" transform="translate(253,468)" />
<path d="M 0,0 L 14,1 L 12,5 L 0,4 Z" fill="#6D6E69" transform="translate(655,387)" />
<path d="M 0,0 L 15,17 L 11,19 L 10,13 L 1,5 Z" fill="#D2B08F" transform="translate(301,366)" />
<path d="M 0,0 L 2,0 L 2,10 L -5,6 L -4,3 Z" fill="#B37E53" transform="translate(320,680)" />
<path d="M 0,0 L 0,3 L -12,9 L -15,8 L -5,1 Z" fill="#C39173" transform="translate(419,603)" />
<path d="M 0,0 L 12,12 L 7,11 L -2,3 Z" fill="#DCBEA2" transform="translate(690,456)" />
<path d="M 0,0 L 14,8 L 13,11 L 0,3 Z" fill="#C99B7B" transform="translate(391,288)" />
<path d="M 0,0 L 3,2 L 0,27 Z" fill="#C08958" transform="translate(535,165)" />
<path d="M 0,0 L 3,1 L 3,15 L 0,17 Z" fill="#A46541" transform="translate(475,760)" />
<path d="M 0,0 L 3,1 L -14,18 L -15,15 L -2,2 Z" fill="#AC8669" transform="translate(873,519)" />
<path d="M 0,0 L 2,23 L -1,22 Z" fill="#9F5D3B" transform="translate(664,364)" />
<path d="M 0,0 L 11,0 L 17,3 L -1,3 L -11,11 L -9,6 Z" fill="#0B8291" transform="translate(506,323)" />
<path d="M 0,0 L 16,11 L 16,13 L 11,12 L 0,3 Z" fill="#AF794E" transform="translate(535,496)" />
<path d="M 0,0 L 4,19 L 0,20 Z" fill="#CAC3B3" transform="translate(531,454)" />
<path d="M 0,0 L 1,8 L -10,9 L -2,2 Z" fill="#B08466" transform="translate(508,288)" />
<path d="M 0,0 L 2,0 L 2,24 L -1,18 Z" fill="#AF7153" transform="translate(476,619)" />
<path d="M 0,0 L 6,5 L 1,4 L -7,10 L -9,10 L -7,6 Z" fill="#BD9378" transform="translate(684,382)" />
<path d="M 0,0 L 3,1 L 2,6 L -1,12 L -7,9 L -2,6 Z" fill="#727E7A" transform="translate(472,319)" />
<path d="M 0,0 L 0,3 L -15,19 L -17,19 L -15,15 Z" fill="#E5C9A8" transform="translate(350,298)" />
<path d="M 0,0 L 1,31 L 4,31 L 0,35 Z" fill="#C78B59" transform="translate(601,758)" />
<path d="M 0,0 L 11,8 L 10,12 L -1,2 Z" fill="#BF8A6D" transform="translate(651,631)" />
<path d="M 0,0 L 16,1 L 8,3 L -8,3 L -7,1 L -1,1 Z" fill="#BB8A71" transform="translate(793,514)" />
<path d="M 0,0 L 16,14 L 16,16 L 12,15 L 0,4 Z" fill="#92A5A2" transform="translate(616,456)" />
<path d="M 0,0 L 0,3 L -16,20 L -18,21 L -16,17 L -5,5 Z" fill="#BD895B" transform="translate(295,414)" />
<path d="M 0,0 L 2,1 L -7,18 L -9,18 L -7,9 Z" fill="#263541" transform="translate(542,616)" />
<path d="M 0,0 L 3,2 L 4,19 L 2,20 L 0,9 Z" fill="#72908F" transform="translate(467,334)" />
<path d="M 0,0 L 4,0 L 4,2 L -6,12 L -9,12 L -7,8 Z" fill="#DCB184" transform="translate(292,358)" />
<path d="M 0,0 L 1,21 L -1,1 Z" fill="#7B9290" transform="translate(468,725)" />
<path d="M 0,0 L 2,2 L -7,7 L -16,17 L -15,12 L -10,6 L -3,2 Z" fill="#127D8E" transform="translate(501,701)" />
<path d="M 0,0 L 13,11 L 12,14 L 0,2 Z" fill="#A0603F" transform="translate(347,521)" />
<path d="M 0,0 L 2,1 L -15,16 L -14,12 L -3,3 Z" fill="#AB7443" transform="translate(679,517)" />
<path d="M 0,0 L 3,3 L 2,8 L 4,9 L 1,21 L -2,26 L -3,24 L 0,16 Z" fill="#0D6A77" transform="translate(680,422)" />
<path d="M 0,0 L 5,3 L 5,7 L 0,11 Z" fill="#B17756" transform="translate(703,680)" />
<path d="M 0,0 L 2,0 L 2,3 L -8,10 L -11,10 L -9,6 Z" fill="#D5BCA2" transform="translate(543,471)" />
<path d="M 0,0 L 4,2 L 4,21 L 2,19 Z" fill="#C5AC89" transform="translate(463,332)" />
<path d="M 0,0 L 7,2 L 12,10 L 7,9 L 0,2 Z" fill="#A79C8A" transform="translate(475,758)" />
<path d="M 0,0 L 4,1 L 8,6 L 8,12 L 0,3 Z" fill="#787B74" transform="translate(682,400)" />
<path d="M 0,0 L 6,15 L 6,22 L 3,10 L 1,10 Z" fill="#A48F74" transform="translate(552,706)" />
<path d="M 0,0 L 11,9 L 10,12 L 0,4 Z" fill="#B5866B" transform="translate(700,673)" />
<path d="M 0,0 L 3,1 L 3,18 L 0,11 Z" fill="#B17590" transform="translate(415,424)" />
<path d="M 0,0 L 13,7 L 12,9 L 8,8 L 1,3 Z" fill="#C89D80" transform="translate(420,306)" />
<path d="M 0,0 L 4,11 L 2,16 L 0,16 Z" fill="#99A2A5" transform="translate(531,560)" />
<path d="M 0,0 L 11,0 L 15,3 L 1,3 Z" fill="#D9AD92" transform="translate(402,514)" />
<path d="M 0,0 L 14,0 L 12,3 L 3,4 Z" fill="#CAA280" transform="translate(213,514)" />
<path d="M 0,0 L 2,1 L -12,15 L -12,12 L -5,4 Z" fill="#9D6E59" transform="translate(762,561)" />
<path d="M -5,5 L -3,7 L -14,16 L -17,16 L -12,10 Z" fill="#9C5E3C" transform="translate(565,537)" />
<path d="M 0,0 L 12,12 L 5,10 L 0,3 Z" fill="#A2735A" transform="translate(782,479)" />
<path d="M 0,0 L 4,4 L 1,5 L 0,29 Z" fill="#C08C6B" transform="translate(656,280)" />
<path d="M 0,0 L 2,2 L -9,13 L -11,11 Z" fill="#321F17" transform="translate(734,526)" />
<path d="M 0,0 L 2,1 L -3,5 L -11,10 L -14,9 Z M -16,10 L -14,11 L -18,13 Z" fill="#0A7385" transform="translate(565,582)" />
<path d="M 0,0 L 3,1 L -5,9 L -7,5 L -4,3 L -6,1 Z" fill="#996F59" transform="translate(809,514)" />
<path d="M 0,0 L 14,0 L 9,1 L 9,3 L 0,2 Z" fill="#28201C" transform="translate(611,510)" />
<path d="M 0,0 L 2,0 L 0,12 L -4,16 L -3,11 Z" fill="#607679" transform="translate(631,494)" />
<path d="M 0,0 L 15,10 L 14,13 L 0,2 Z" fill="#B17E4F" transform="translate(688,460)" />
<path d="M 0,0 L 1,4 L -17,7 L -8,2 L 0,2 Z" fill="#81448A" transform="translate(368,387)" />
<path d="M 0,0 L 11,6 L 11,8 L 7,7 L 0,3 Z" fill="#D6B393" transform="translate(451,325)" />
<path d="M 0,0 L 2,1 L -9,12 L -11,11 L -2,1 Z" fill="#AA7E69" transform="translate(229,492)" />
<path d="M 0,0 L 2,2 L 0,21 L -2,22 L -2,13 Z" fill="#A9886E" transform="translate(697,427)" />
<path d="M 0,0 L 5,5 L 4,10 L 0,16 L 3,4 L -1,2 Z" fill="#B17973" transform="translate(329,400)" />
<path d="M 0,0 L 7,6 L -4,7 L -3,4 L -3,6 L 0,6 Z" fill="#AD8A6A" transform="translate(672,503)" />
<path d="M 0,0 L 5,0 L 5,2 L -10,6 L -10,3 Z" fill="#93487E" transform="translate(363,387)" />
<path d="M 0,0 L 1,4 L -2,5 L -4,12 L -9,14 L -3,3 L -1,3 Z" fill="#96836E" transform="translate(474,314)" />
<path d="M 0,0 L 8,5 L 7,8 L -2,2 Z" fill="#B98C71" transform="translate(433,313)" />
<path d="M 0,0 L 11,7 L 10,11 L 3,5 Z" fill="#C89F7C" transform="translate(208,578)" />
<path d="M 0,0 L 2,1 L 1,19 L -2,4 Z" fill="#7A4379" transform="translate(330,420)" />
<path d="M 0,0 L 10,7 L 9,11 L 2,4 Z" fill="#9A775E" transform="translate(681,396)" />
<path d="M 0,0 L 1,5 L -14,8 L -2,2 Z" fill="#D7A097" transform="translate(368,382)" />
<path d="M 0,0 L 2,1 L 2,16 L -1,1 Z" fill="#D6BF9D" transform="translate(556,335)" />
<path d="M 0,0 L 4,13 L 11,13 L 2,14 L 0,7 Z" fill="#B67A70" transform="translate(396,495)" />
<path d="M 0,0 L 9,8 L 0,5 Z" fill="#C3A483" transform="translate(548,173)" />
<path d="M 0,0 L 1,23 L -2,20 L -1,17 Z" fill="#276FA3" transform="translate(506,592)" />
<path d="M 0,0 L 4,0 L 14,10 L 3,4 Z" fill="#C58587" transform="translate(404,517)" />
<path d="M 0,0 L 1,3 L -6,17 L -8,15 L -4,9 Z" fill="#3B2039" transform="translate(413,441)" />
<path d="M 0,0 L 3,4 L -8,13 L -2,5 Z" fill="#BF9A7F" transform="translate(320,389)" />
<path d="M 0,0 L 12,1 L 16,4 L 0,1 Z" fill="#7A355F" transform="translate(375,387)" />
<path d="M 0,0 L 9,4 L 8,8 L 6,5 L 1,4 Z" fill="#C19376" transform="translate(409,299)" />
<path d="M 0,0 L 9,9 L 2,5 L 2,8 L 0,8 Z" fill="#CAB499" transform="translate(514,138)" />
<path d="M 0,0 L 9,6 L 9,9 L -1,2 Z" fill="#BB804E" transform="translate(327,641)" />
<path d="M 0,0 L 1,15 L -2,18 L -1,8 Z" fill="#A49B90" transform="translate(695,428)" />
<path d="M 0,0 L 2,2 L -10,10 L -2,2 Z" fill="#323E42" transform="translate(542,369)" />
<path d="M 0,0 L 0,3 L -7,10 L -11,11 L -5,4 Z" fill="#A66C49" transform="translate(507,287)" />
<path d="M 0,0 L 3,0 L 4,3 L -5,8 L 0,1 Z" fill="#5E8489" transform="translate(489,690)" />
<path d="M 0,0 L 2,1 L -10,11 L -10,8 L -2,2 Z" fill="#656963" transform="translate(617,520)" />
<path d="M 0,0 L 1,4 L -9,12 L -11,11 Z" fill="#D1A497" transform="translate(335,454)" />
<path d="M 0,0 L 3,3 L 4,13 L -1,3 Z" fill="#8C5574" transform="translate(409,405)" />
<path d="M 0,0 L 1,5 L -10,12 L -8,8 Z" fill="#CFAA92" transform="translate(508,255)" />
<path d="M 0,0 L -3,8 L -7,10 L -7,7 Z" fill="#C8A588" transform="translate(321,675)" />
<path d="M 0,0 L 1,11 L -3,13 L -1,3 Z" fill="#BF8E69" transform="translate(539,632)" />
<path d="M 0,0 L 15,0 L 2,3 Z" fill="#C0967E" transform="translate(281,514)" />
<path d="M 0,0 L 2,0 L 2,18 L -1,5 Z" fill="#82806C" transform="translate(628,473)" />
<path d="M 0,0 L 3,1 L -6,10 L -7,7 L -3,3 Z" fill="#B5967B" transform="translate(268,444)" />
<path d="M 0,0 L 4,14 L 3,17 L 0,12 Z" fill="#918D76" transform="translate(606,434)" />
<path d="M 0,0 L 5,1 L 2,3 L -9,3 L -5,1 Z" fill="#877462" transform="translate(645,385)" />
<path d="M 0,0 L 7,10 L -1,5 L -2,1 Z" fill="#B2B39D" transform="translate(480,371)" />
<path d="M 0,0 L 2,11 L -1,13 L -1,1 Z" fill="#AA754A" transform="translate(608,775)" />
<path d="M 0,0 L 1,11 L -2,13 L -1,1 Z" fill="#A5A89B" transform="translate(556,725)" />
<path d="M -2,1 L 0,2 L -9,11 L -10,7 L -4,3 Z" fill="#7A7567" transform="translate(484,694)" />
<path d="M 0,0 L 7,5 L 7,8 L 0,3 Z" fill="#C28F71" transform="translate(665,643)" />
<path d="M 0,0 L 9,4 L 5,6 L -2,3 Z" fill="#D2AD8A" transform="translate(602,600)" />
<path d="M 0,0 L 3,1 L 0,18 Z" fill="#D4B392" transform="translate(584,591)" />
<path d="M 0,0 L 2,2 L -6,10 L -7,7 Z" fill="#301F16" transform="translate(743,517)" />
<path d="M 0,0 L 16,0 L 14,3 L 0,1 Z" fill="#C5A588" transform="translate(865,514)" />
<path d="M 0,0 L 2,1 L -4,8 L -8,10 L -6,6 Z" fill="#DD9B92" transform="translate(407,460)" />
<path d="M 0,0 L 5,0 L 0,5 L -5,5 Z" fill="#CDA683" transform="translate(576,449)" />
<path d="M 0,0 L 5,11 L 4,13 L 1,12 Z" fill="#97816D" transform="translate(693,411)" />
<path d="M 0,0 L 0,3 L -8,10 L -10,10 L -9,7 Z" fill="#A4876E" transform="translate(486,690)" />
<path d="M 0,0 L 2,0 L 0,4 L -7,10 L -7,7 L -1,3 Z" fill="#392523" transform="translate(651,609)" />
<path d="M 0,0 L 2,0 L 1,4 L -4,6 L -4,2 Z" fill="#C79477" transform="translate(401,611)" />
<path d="M 0,0 L 2,0 L 0,4 L -7,10 L -6,6 L 0,2 Z" fill="#AB886B" transform="translate(797,595)" />
<path d="M 0,0 L 2,2 L -6,10 L -7,7 L -1,3 Z" fill="#32211E" transform="translate(684,576)" />
<path d="M -2,1 L 0,2 L -7,7 L -10,6 L -6,2 Z" fill="#606A68" transform="translate(564,553)" />
<path d="M 0,0 L 3,1 L -5,9 L -4,3 Z" fill="#7F5544" transform="translate(771,552)" />
<path d="M 0,0 L 3,1 L -2,5 L -10,7 L -6,3 Z" fill="#907765" transform="translate(581,541)" />
<path d="M 0,0 L 16,0 L 0,3 Z" fill="#CEC1B2" transform="translate(531,514)" />
<path d="M 0,0 L 1,12 L -2,11 L -1,3 Z" fill="#A9704F" transform="translate(508,818)" />
<path d="M 0,0 L 6,5 L 6,8 L 0,4 Z" fill="#C29780" transform="translate(643,623)" />
<path d="M 0,0 L 2,1 L -4,4 L -5,7 L -9,7 L -6,4 Z" fill="#897667" transform="translate(544,562)" />
<path d="M 0,0 L 2,1 L -8,7 L -12,8 L -9,5 Z" fill="#92755E" transform="translate(608,526)" />
<path d="M 0,0 L 3,1 L -2,6 L -7,9 L -5,5 Z" fill="#94755E" transform="translate(617,517)" />
<path d="M 0,0 L 10,0 L 8,3 L 1,2 Z" fill="#CCAF93" transform="translate(143,514)" />
<path d="M 0,0 L -2,7 L -7,7 L -6,4 Z" fill="#D3A3B0" transform="translate(399,465)" />
<path d="M 0,0 L 10,10 L -2,2 Z" fill="#D3A77E" transform="translate(690,458)" />
<path d="M 0,0 L 3,8 L 0,10 L -1,1 Z" fill="#834C88" transform="translate(331,443)" />
<path d="M 0,0 L 6,0 L 6,3 L -6,1 Z" fill="#556568" transform="translate(661,389)" />
<path d="M 0,0 L 6,6 L 3,6 L -1,1 Z" fill="#BF8D6D" transform="translate(674,651)" />
<path d="M 0,0 L 7,6 L 6,9 L -1,3 Z" fill="#B48057" transform="translate(481,548)" />
<path d="M 0,0 L 2,11 L -2,10 L 0,10 L -1,3 Z" fill="#845082" transform="translate(354,499)" />
<path d="M 0,0 L 2,1 L 2,10 L -1,6 L -1,1 Z" fill="#895886" transform="translate(393,496)" />
<path d="M 0,0 L 11,9 L 8,9 L 0,2 Z" fill="#AD8266" transform="translate(858,485)" />
<path d="M 0,0 L 5,2 L 5,6 L -1,3 Z" fill="#D29BA7" transform="translate(346,467)" />
<path d="M 0,0 L 2,0 L 1,4 L -5,6 L -3,2 Z" fill="#CBB196" transform="translate(604,430)" />
<path d="M 0,0 L 1,10 L -3,2 Z" fill="#7F908C" transform="translate(608,427)" />
<path d="M 0,0 L 2,1 L -6,9 L -7,7 L -2,1 Z" fill="#0D7988" transform="translate(642,415)" />
<path d="M 0,0 L 3,11 L 0,9 Z" fill="#2E3D41" transform="translate(551,327)" />
<path d="M 0,0 L 3,1 L -5,9 L -5,6 Z" fill="#9F826A" transform="translate(481,305)" />
<path d="M 0,0 L 1,8 L 4,8 L 0,12 Z" fill="#BB8B63" transform="translate(601,781)" />
<path d="M 0,0 L 2,1 L -5,6 L -10,6 L -6,3 Z" fill="#D3BFA5" transform="translate(536,766)" />
<path d="M 0,0 L 2,3 L -3,13 L -4,10 Z" fill="#197692" transform="translate(525,621)" />
<path d="M 0,0 L 7,1 L 8,5 L 1,2 Z" fill="#D29EA1" transform="translate(456,600)" />
<path d="M 0,0 L 3,1 L -1,5 L -7,4 L -3,2 Z" fill="#C39D7A" transform="translate(595,585)" />
<path d="M 0,0 L 9,8 L 7,9 L 3,5 Z" fill="#A17C62" transform="translate(200,570)" />
<path d="M 0,0 L 3,1 L -4,8 L -5,5 Z" fill="#BE9472" transform="translate(693,561)" />
<path d="M 0,0 L 6,6 L 1,5 Z" fill="#BFA590" transform="translate(598,504)" />
<path d="M 0,0 L 3,1 L -6,7 L -7,4 Z" fill="#412944" transform="translate(399,463)" />
<path d="M 0,0 L 2,1 L -5,9 L -6,6 L -2,2 Z" fill="#AF8D73" transform="translate(281,431)" />
<path d="M 0,0 L 1,3 L -2,11 L -6,12 Z" fill="#AD9375" transform="translate(608,414)" />
<path d="M 0,0 L 1,3 L -6,9 L -5,5 Z" fill="#BB875B" transform="translate(318,391)" />
<path d="M 0,0 L 2,0 L 4,11 L 2,11 L 0,6 Z" fill="#9A9C8D" transform="translate(550,319)" />
<path d="M 0,0 L 4,2 L 5,7 L -1,2 Z" fill="#C79374" transform="translate(657,636)" />
<path d="M 0,0 L 5,4 L 4,7 L -2,2 Z" fill="#6E689F" transform="translate(487,569)" />
<path d="M 0,0 L 5,2 L 8,7 L -1,1 Z" fill="#A0728F" transform="translate(482,563)" />
<path d="M 0,0 L 9,5 L 5,6 L 0,2 Z" fill="#A25F53" transform="translate(390,564)" />
<path d="M 0,0 L 2,2 L -5,8 L -6,6 L -1,1 Z" fill="#B27F50" transform="translate(670,525)" />
<path d="M 0,0 L 5,3 L -8,3 L -7,1 L -1,1 Z" fill="#C88D6C" transform="translate(793,514)" />
<path d="M 0,0 L 1,3 L -4,10 L -5,7 L -1,1 Z" fill="#116D7C" transform="translate(490,708)" />
<path d="M 0,0 L 2,0 L -2,4 Z" fill="#AA876A" transform="translate(759,633)" />
<path d="M 0,0 L 3,0 L 2,4 L -2,5 L -2,2 Z" fill="#BC8972" transform="translate(648,615)" />
<path d="M 0,0 L 2,1 L -5,8 L -6,4 L -1,1 Z" fill="#EED0B2" transform="translate(648,549)" />
<path d="M 0,0 L 9,7 L 6,7 Z" fill="#AC8260" transform="translate(166,536)" />
<path d="M 0,0 L 3,1 L 3,6 L 0,9 Z" fill="#7E7C6D" transform="translate(628,491)" />
<path d="M 0,0 L 2,0 L 0,4 L -5,8 L -4,4 L 0,2 Z" fill="#BA9A7F" transform="translate(253,459)" />
<path d="M 0,0 L 3,3 L 2,8 L -1,5 Z" fill="#874A6E" transform="translate(406,401)" />
<path d="M 0,0 L 3,1 L -4,6 L -6,6 L -6,3 Z" fill="#DA9C96" transform="translate(350,390)" />
<path d="M 0,0 L 1,5 L -5,5 L -3,1 Z" fill="#526569" transform="translate(650,386)" />
<path d="M -5,4 L -3,5 L -6,11 L -9,8 Z" fill="#AF7A51" transform="translate(389,267)" />
<path d="M 0,0 L 3,12 L 0,12 Z" fill="#A97449" transform="translate(599,782)" />
<path d="M 0,0 L 2,4 L -3,7 L -4,4 Z" fill="#CDA687" transform="translate(350,649)" />
<path d="M 0,0 L 2,2 L -5,8 L -4,4 L -2,4 Z" fill="#2F1F1B" transform="translate(675,585)" />
<path d="M 0,0 L 3,1 L -4,7 L -3,3 Z" fill="#9F7C5F" transform="translate(873,519)" />
<path d="M 0,0 L 0,8 L -3,6 L -2,2 Z" fill="#D5B99F" transform="translate(300,348)" />
<path d="M 0,0 L 2,1 L -5,8 L -5,5 Z" fill="#0F7A87" transform="translate(501,326)" />
<path d="M 0,0 L 2,0 L 0,4 L -5,7 L -6,5 L 0,2 Z" fill="#A78165" transform="translate(316,672)" />
<path d="M 0,0 L 5,2 L 8,6 L 5,6 Z" fill="#AF8563" transform="translate(270,640)" />
<path d="M 0,0 L 0,3 L -6,6 L -8,4 Z" fill="#273135" transform="translate(572,592)" />
<path d="M 0,0 L 5,0 L -1,7 L 1,2 Z" fill="#65797D" transform="translate(622,514)" />
<path d="M 0,0 L 2,2 L -5,8 L -7,7 Z" fill="#BA895B" transform="translate(167,485)" />
<path d="M 0,0 L 7,6 L 0,2 Z" fill="#CAA98B" transform="translate(561,467)" />
<path d="M 0,0 L 2,0 L 0,4 L -4,8 L -6,7 Z" fill="#D6BA9C" transform="translate(195,453)" />
<path d="M 0,0 L 8,7 L 0,2 Z" fill="#A57A61" transform="translate(749,447)" />
<path d="M 0,0 L 7,1 L -2,3 Z" fill="#617779" transform="translate(641,388)" />
<path d="M 0,0 L 3,1 L -1,8 L -3,6 Z" fill="#2F393A" transform="translate(547,361)" />
<path d="M 0,0 L -1,7 L -4,7 L -2,3 Z" fill="#688184" transform="translate(472,324)" />
<path d="M 0,0 L 1,3 L -3,7 L -5,7 L -3,3 Z" fill="#C5B098" transform="translate(365,282)" />
  </g>

    <!-- Definitions -->
    <defs>
    <!-- Vibrant electric cyan for trunk (consistent luminous cyan, no dark-blue fade) -->
    <linearGradient id="neon-cyan" x1="0" y1="340" x2="0" y2="730" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#38BDF8" />
      <stop offset="50%" stop-color="#00F5FF" />
      <stop offset="100%" stop-color="#00E5FF" />
    </linearGradient>

    <!-- Harmonious violet-to-cyan gradient along the left branch (blending seamlessly into the trunk) -->
    <linearGradient id="neon-violet" x1="372" y1="433" x2="512" y2="620" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#E879F9" />
      <stop offset="35%" stop-color="#C084FC" />
      <stop offset="75%" stop-color="#818CF8" />
      <stop offset="100%" stop-color="#00F5FF" />
    </linearGradient>

    <!-- Harmonious solar amber-to-cyan gradient along the right branch (blending seamlessly into the trunk) -->
    <linearGradient id="neon-amber" x1="652" y1="433" x2="512" y2="620" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#F59E0B" />
      <stop offset="40%" stop-color="#D97706" />
      <stop offset="75%" stop-color="#0EA5E9" />
      <stop offset="100%" stop-color="#00F5FF" />
    </linearGradient>

    <!-- Crisp multi-stage glow: radiant intensity contained inside the 40px casing groove -->
    <filter id="neon-glow" x="-20%" y="-20%" width="140%" height="140%">
      <feGaussianBlur in="SourceGraphic" stdDeviation="3.2" result="blur_wide" />
      <feGaussianBlur in="SourceGraphic" stdDeviation="1.2" result="blur_tight" />
      <feMerge>
        <feMergeNode in="blur_wide" />
        <feMergeNode in="blur_tight" />
        <feMergeNode in="SourceGraphic" />
      </feMerge>
    </filter>
  </defs>

  <!-- Clean Mathematical Git Tree (Git Triad: Cyan Trunk, Violet Left Feature, Solar Amber Right Feature) -->
  <g id="git-tree-clean">
    <!-- 1. Dark Channel / Casing Carved through Wood (40px wide) -->
    <g id="git-casing" fill="none" stroke="#162232" stroke-width="40" stroke-linecap="round" stroke-linejoin="round">
      <path d="M 512,730 L 512,342" />
      <path d="M 512,620 C 512,600 372,535 372,505 L 372,433" />
      <path d="M 512,620 C 512,600 652,535 652,505 L 652,433" />
      <!-- Node casing well disks (radius 38px) -->
      <circle cx="512" cy="730" r="38" fill="#162232" stroke="none" />
      <circle cx="512" cy="342" r="38" fill="#162232" stroke="none" />
      <circle cx="372" cy="433" r="38" fill="#162232" stroke="none" />
      <circle cx="652" cy="433" r="38" fill="#162232" stroke="none" />
    </g>

    <!-- 2. Radiant Neon Traces with SVG Glow Filter (14.5px wide = 20% wider) -->
    <g id="git-neon-traces" filter="url(#neon-glow)" fill="none" stroke-linecap="round" stroke-linejoin="round">
      <!-- Outer trunk (cyan) -->
      <path d="M 512,730 L 512,342" stroke="url(#neon-cyan)" stroke-width="14.5" />
      <!-- Right branch (solar amber) -->
      <path d="M 512,620 C 512,600 652,535 652,505 L 652,433" stroke="url(#neon-amber)" stroke-width="14.5" />
      <!-- Left branch (violet smoothly transitioning into cyan trunk) -->
      <path d="M 512,620 C 512,600 372,535 372,505 L 372,433" stroke="url(#neon-violet)" stroke-width="14.5" />

      <!-- Inner high-intensity center trace (4.2px wide = 20% wider) -->
      <path d="M 512,730 L 512,342" stroke="#ffffff" stroke-width="4.2" opacity="0.95" />
      <path d="M 512,620 C 512,600 652,535 652,505 L 652,433" stroke="#ffffff" stroke-width="4.2" opacity="0.95" />
      <path d="M 512,620 C 512,600 372,535 372,505 L 372,433" stroke="#ffffff" stroke-width="4.2" opacity="0.9" />

      <!-- Commit Node Rings (11px wide stroke = 20% wider, radius 24px) -->
      <!-- Bottom Root Node -->
      <circle cx="512" cy="730" r="24" stroke="url(#neon-cyan)" stroke-width="11" fill="#162232" />
      <circle cx="512" cy="730" r="24" stroke="#ffffff" stroke-width="3" fill="none" opacity="0.95" />

      <!-- Top Center Node -->
      <circle cx="512" cy="342" r="24" stroke="url(#neon-cyan)" stroke-width="11" fill="#162232" />
      <circle cx="512" cy="342" r="24" stroke="#ffffff" stroke-width="3" fill="none" opacity="0.95" />

      <!-- Left Node (Violet) -->
      <circle cx="372" cy="433" r="24" stroke="#C084FC" stroke-width="11" fill="#162232" />
      <circle cx="372" cy="433" r="24" stroke="#ffffff" stroke-width="3" fill="none" opacity="0.95" />

      <!-- Right Node (Solar Amber) -->
      <circle cx="652" cy="433" r="24" stroke="#F59E0B" stroke-width="11" fill="#162232" />
      <circle cx="652" cy="433" r="24" stroke="#ffffff" stroke-width="3" fill="none" opacity="0.95" />
    </g>
  </g>
</svg>"""

_FAVICON_SVG_TEMPLATE = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" aria-label="Parquet.SourceGenerator" role="img" version="1.1">
  <title>Parquet.SourceGenerator</title>
  <desc>High-contrast diamond parquet favicon cut with Git Triad: Cyan trunk, Violet left branch, Solar Amber right branch.</desc>
  <defs>
    <!-- Cyan trunk gradient -->
    <linearGradient id="fav-cyan" x1="0" y1="170" x2="0" y2="370" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#38BDF8" />
      <stop offset="50%" stop-color="#00F5FF" />
      <stop offset="100%" stop-color="#00E5FF" />
    </linearGradient>

    <!-- Violet left branch gradient -->
    <linearGradient id="fav-violet" x1="186" y1="216" x2="256" y2="310" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#E879F9" />
      <stop offset="50%" stop-color="#C084FC" />
      <stop offset="100%" stop-color="#00F5FF" />
    </linearGradient>

    <!-- Solar Amber right branch gradient -->
    <linearGradient id="fav-amber" x1="326" y1="216" x2="256" y2="310" gradientUnits="userSpaceOnUse">
      <stop offset="0%" stop-color="#F59E0B" />
      <stop offset="50%" stop-color="#D97706" />
      <stop offset="100%" stop-color="#00F5FF" />
    </linearGradient>

    <filter id="fav-glow" x="-20%" y="-20%" width="140%" height="140%">
      <feGaussianBlur in="SourceGraphic" stdDeviation="2.5" result="blur" />
      <feMerge>
        <feMergeNode in="blur" />
        <feMergeNode in="SourceGraphic" />
      </feMerge>
    </filter>
  </defs>

  <!-- Dark card background -->
  <rect width="512" height="512" rx="64" fill="#19222F" />

  <!-- Coarse 4-quadrant diamond parquet planks (rotated 45 deg, center 256, 256) -->
  <g transform="translate(256, 256) rotate(45)">
    <!-- Top-left quadrant -->
    <path d="M 0,0 L -150,0 L -150,-150 L 0,-150 Z" fill="#D5A370" />
    <!-- Top-right quadrant -->
    <path d="M 0,0 L 0,-150 L 150,-150 L 150,0 Z" fill="#BB7A54" />
    <!-- Bottom-left quadrant -->
    <path d="M 0,0 L -150,0 L -150,150 L 0,150 Z" fill="#C28156" />
    <!-- Bottom-right quadrant -->
    <path d="M 0,0 L 0,150 L 150,150 L 150,0 Z" fill="#CD9561" />
    <!-- Inner grain line accents -->
    <line x1="-150" y1="-75" x2="0" y2="-75" stroke="#E3C29D" stroke-width="6" opacity="0.6" />
    <line x1="75" y1="-150" x2="75" y2="0" stroke="#9E5D38" stroke-width="6" opacity="0.6" />
    <line x1="-75" y1="0" x2="-75" y2="150" stroke="#96522E" stroke-width="6" opacity="0.6" />
    <line x1="0" y1="75" x2="150" y2="75" stroke="#E1B17F" stroke-width="6" opacity="0.6" />
  </g>

  <!-- Clean Bold Git Triad Tree -->
  <!-- 1. Dark Channel Casing (32px wide) -->
  <g fill="none" stroke="#162232" stroke-width="32" stroke-linecap="round" stroke-linejoin="round">
    <path d="M 256,370 L 256,170" />
    <path d="M 256,310 C 256,300 186,268 186,252 L 186,216" />
    <path d="M 256,310 C 256,300 326,268 326,252 L 326,216" />
    <!-- Node wells (radius 22px) -->
    <circle cx="256" cy="370" r="22" fill="#162232" stroke="none" />
    <circle cx="256" cy="170" r="22" fill="#162232" stroke="none" />
    <circle cx="186" cy="216" r="22" fill="#162232" stroke="none" />
    <circle cx="326" cy="216" r="22" fill="#162232" stroke="none" />
  </g>

  <!-- 2. Radiant Neon Traces (16px wide) + White Inners (4.5px wide) -->
  <g filter="url(#fav-glow)" fill="none" stroke-linecap="round" stroke-linejoin="round">
    <!-- Outer Neon -->
    <path d="M 256,370 L 256,170" stroke="url(#fav-cyan)" stroke-width="16" />
    <path d="M 256,310 C 256,300 186,268 186,252 L 186,216" stroke="url(#fav-violet)" stroke-width="16" />
    <path d="M 256,310 C 256,300 326,268 326,252 L 326,216" stroke="url(#fav-amber)" stroke-width="16" />

    <!-- Core Highlights -->
    <path d="M 256,370 L 256,170" stroke="#ffffff" stroke-width="4.5" opacity="0.95" />
    <path d="M 256,310 C 256,300 186,268 186,252 L 186,216" stroke="#ffffff" stroke-width="4.5" opacity="0.95" />
    <path d="M 256,310 C 256,300 326,268 326,252 L 326,216" stroke="#ffffff" stroke-width="4.5" opacity="0.95" />

    <!-- Commit Nodes (Radius 14, Stroke 7) -->
    <circle cx="256" cy="370" r="14" stroke="url(#fav-cyan)" stroke-width="7" fill="#162232" />
    <circle cx="256" cy="370" r="14" stroke="#ffffff" stroke-width="2.5" fill="none" opacity="0.95" />

    <circle cx="256" cy="170" r="14" stroke="url(#fav-cyan)" stroke-width="7" fill="#162232" />
    <circle cx="256" cy="170" r="14" stroke="#ffffff" stroke-width="2.5" fill="none" opacity="0.95" />

    <circle cx="186" cy="216" r="14" stroke="#C084FC" stroke-width="7" fill="#162232" />
    <circle cx="186" cy="216" r="14" stroke="#ffffff" stroke-width="2.5" fill="none" opacity="0.95" />

    <circle cx="326" cy="216" r="14" stroke="#F59E0B" stroke-width="7" fill="#162232" />
    <circle cx="326" cy="216" r="14" stroke="#ffffff" stroke-width="2.5" fill="none" opacity="0.95" />
  </g>
</svg>"""


_TEMPLATES: dict[str, str] = {
    "master": _MASTER_SVG_TEMPLATE,
    "favicon": _FAVICON_SVG_TEMPLATE,
}


def generate_svg(variant: str | None = DEFAULT_VARIANT) -> str:
    """Generate the SVG XML string for the specified brand mark variant.

    Raises:
        UnknownVariantError: If `variant` is not declared in `VARIANTS`.
    """
    return _TEMPLATES[resolve_variant(variant, VARIANTS, DEFAULT_VARIANT)]


def build_svg_logo(output_path: Path, variant: str | None = DEFAULT_VARIANT) -> None:
    """Build the resolution-independent vector logo at the specified output path."""
    output_path.parent.mkdir(parents=True, exist_ok=True)
    svg_text = generate_svg(variant=variant)
    output_path.write_text(svg_text, encoding="utf-8")


def export_diamond_cuts(output_dir: Path | None = None) -> dict[str, Path]:
    """Export multi-resolution production cuts (master, 500x500 avatar, 180x180 touch, and favicon suite)."""
    out_dir = output_dir or (Path(__file__).resolve().parents[3] / "assets" / "parquet-source-generator")
    out_dir.mkdir(parents=True, exist_ok=True)

    master_svg = out_dir / "parquet-diamond.svg"
    build_svg_logo(master_svg, variant="master")

    master_png = out_dir / "parquet-diamond-1000x1000.png"
    render_svg(master_svg, master_png, 1000, 1000)

    cut_2000 = out_dir / "parquet-diamond-2000x2000.png"
    render_svg(master_svg, cut_2000, 2000, 2000)

    img = Image.open(master_png).convert("RGBA")
    results: dict[str, Path] = {
        "svg": master_svg,
        "master_png": master_png,
        "cut_2000": cut_2000,
    }

    # 500x500 Avatar Cut
    av500 = img.resize((500, 500), Image.Resampling.LANCZOS)
    p500 = out_dir / "avatar-500x500.png"
    av500.save(p500)
    results["avatar_500"] = p500

    # 180x180 Touch & Web Cut
    av180 = img.resize((180, 180), Image.Resampling.LANCZOS)
    p180 = out_dir / "avatar-180x180.png"
    av180.save(p180)
    results["avatar_180"] = p180

    # Apple Touch Icon
    touch_path = out_dir / "apple-touch-icon.png"
    av180.save(touch_path)
    results["apple_touch"] = touch_path

    # Favicon SVG (simplified high-contrast small-size variant)
    fav_svg = out_dir / "favicon.svg"
    build_svg_logo(fav_svg, variant="favicon")
    results["favicon_svg"] = fav_svg

    # Favicon 512 master rendered from simplified cut
    fav_512_path = out_dir / "favicon-512.png"
    render_svg(fav_svg, fav_512_path, 512, 512)
    fav_img = Image.open(fav_512_path).convert("RGBA")
    results["favicon_512"] = fav_512_path

    # Favicon PNG cuts (48, 32, 16) downsampled from 512
    for sz in (48, 32, 16):
        fav = fav_img.resize((sz, sz), Image.Resampling.LANCZOS)
        fav_path = out_dir / f"favicon-{sz}.png"
        fav.save(fav_path)
        results[f"favicon_{sz}"] = fav_path

    # Favicon ICO
    ico_path = out_dir / "favicon.ico"
    fav_img.save(ico_path, format="ICO", sizes=[(48, 48), (32, 32), (16, 16)])
    results["favicon_ico"] = ico_path

    return results
