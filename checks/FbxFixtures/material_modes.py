"""Lambert color and alpha under the three ModelImporter material modes."""
from pathlib import Path
import sys

root = Path(sys.argv[1])
source = (root / "Multi.fbx").read_text()
factor = '            P: "DiffuseFactor", "Number", "", "A",1'
transparent = '            P: "TransparentColor", "Color", "", "A",0.2,0.4,0.6'
emission = '            P: "EmissiveColor", "Color", "", "A",0.8,0.25,0.1'
strength = '            P: "EmissiveFactor", "Number", "", "A",'
variants = {
    "Hdr": source.replace(factor, factor[:-1] + "2"),
    "Tint": source.replace(factor, transparent),
    "Endpoint": source.replace(factor, '            P: "TransparencyFactor", "Number", "", "A",1'),
    "EndpointTint": source.replace(factor, '            P: "TransparencyFactor", "Number", "", "A",1\n' + transparent),
    "Both": source.replace(factor, '            P: "TransparencyFactor", "Number", "", "A",0.7\n'
                                   '            P: "Opacity", "Number", "", "A",0.6'),
    "Zero": source.replace(factor, '            P: "Opacity", "Number", "", "A",0'),
    "Factor": source.replace(factor, factor[:-1] + "0.5"),
    "NoColor": source.replace('            P: "DiffuseColor", "Color", "", "A",1,0.25,0.125', ""),
    "NoFactor": source.replace(factor, ""),
    "Transparency": source.replace(factor, '            P: "TransparencyFactor", "Number", "", "A",0.2'),
    "Opacity": source.replace(factor, '            P: "Opacity", "Number", "", "A",0.3'),
    "Glow": source.replace(factor, emission + "\n" + strength + "3"),
    "GlowOff": source.replace(factor, emission + "\n" + strength + "0"),
    "GlowDefault": source.replace(factor, emission),
    "GlowGlass": source.replace(factor, emission + "\n" + strength + "0.5\n"
                                '            P: "TransparencyFactor", "Number", "", "A",0.2'),
}
for mode in range(3):
    cases = variants if mode else {"None": source}
    for index, (name, text) in enumerate(cases.items()):
        model = root / f"MatMode{mode}{name}.fbx"
        model.write_text(text)
        model.with_suffix(".fbx.meta").write_text(f"""fileFormatVersion: 2
guid: 99aabbbbbbbbbbbbbbbbbbbbbbbbbb{mode}{index:x}
ModelImporter:
  serializedVersion: 22200
  materials:
    materialImportMode: {mode}
""")
