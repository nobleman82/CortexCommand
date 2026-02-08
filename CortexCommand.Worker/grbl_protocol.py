import re

class GrblProtocol:
    def __init__(self):
        self.status_regex = re.compile(r"<(.*?)>")

    def parse_status(self, line):
        match = self.status_regex.search(line)
        if not match:
            return None

        content = match.group(1)
        # Ersetze Pipes durch Kommas für einheitliches Splitting
        normalized = content.replace('|', ',')
        parts = normalized.split(',')
        
        res = {
            "state": parts[0],
            "mpos": {"x": 0.0, "y": 0.0, "z": 0.0},
            "wpos": {"x": 0.0, "y": 0.0, "z": 0.0},
            "limits": {"x": False, "y": False, "z": False, "probe": False},
            "feed": 0,
            "spindle": 0,
            "raw": line
        }

        for i, part in enumerate(parts):
            # 1. Maschinen-Position
            if "MPos:" in part:
                try:
                    res["mpos"]["x"] = float(part.split(':')[-1])
                    res["mpos"]["y"] = float(parts[i+1])
                    res["mpos"]["z"] = float(parts[i+2])
                except: pass
            
            # 2. Arbeits-Position
            elif "WPos:" in part:
                try:
                    res["wpos"]["x"] = float(part.split(':')[-1])
                    res["wpos"]["y"] = float(parts[i+1])
                    res["wpos"]["z"] = float(parts[i+2])
                except: pass
            
            # 3. Limit Switches (Format v0.9: Lim:000)
            elif "Lim:" in part:
                lims = part.split(':')[-1]
                if len(lims) >= 3:
                    res["limits"]["x"] = lims[0] == '1'
                    res["limits"]["y"] = lims[1] == '1'
                    res["limits"]["z"] = lims[2] == '1'

            # 4. Pin Status (Format v1.1: Pn:XYZP)
            elif "Pn:" in part:
                pins = part.split(':')[-1]
                res["limits"]["x"] = "X" in pins
                res["limits"]["y"] = "Y" in pins
                res["limits"]["z"] = "Z" in pins
                res["limits"]["probe"] = "P" in pins

            # 5. Feed / Spindle (Format FS:500,8000)
            elif "FS:" in part:
                try:
                    f_s = part.split(':')[-1]
                    res["feed"] = int(f_s)
                    res["spindle"] = int(parts[i+1])
                except: pass
        
        return res