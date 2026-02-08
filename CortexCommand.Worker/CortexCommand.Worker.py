import asyncio
import json
import websockets
import serial_asyncio
import sys
import re
from websockets.exceptions import ConnectionClosedOK, ConnectionClosedError

# Konfiguration
SERIAL_PORT = 'COM4'
BAUD_RATE = 115200
WS_PORT = 7125

class CortexWorker:
    def __init__(self):
        try:
            from grbl_protocol import GrblProtocol
            self.protocol_handler = GrblProtocol()
        except ImportError:
            self.protocol_handler = None

        self.connected_clients = set()
        self.serial_transport = None
        self.last_status = {}
        self.ok_received = asyncio.Event()
        self.ok_received.set()

    async def broadcast(self, message):
        if self.connected_clients:
            msg_str = json.dumps(message)
            # Kopie der Liste für Thread-Sicherheit beim Senden
            clients = list(self.connected_clients)
            await asyncio.gather(*[c.send(msg_str) for c in clients], return_exceptions=True)

    def handle_serial_data(self, line):
        line = line.replace('\r', '').replace('\n', '').strip()
        if not line: return

        # 1. Roh-Daten (alles außer Status)
        if not line.startswith("<"):
            # Verhindert Spam im Terminal durch 'ok'
            if line != "ok":
                print(f"GRBL -> Python: {line}")
            asyncio.create_task(self.broadcast({"type": "grbl_raw", "data": line}))

        # 2. Flusskontrolle
        if line == "ok" or "error" in line or "ALARM" in line:
            self.ok_received.set()
            if "ok" in line:
                asyncio.create_task(self.broadcast({"type": "ack", "data": "ok"}))

        # 3. Status-Meldungen (Parsing)
        if line.startswith("<") and self.protocol_handler:
            status = self.protocol_handler.parse_status(line)
            if status:
                self.last_status = status
                asyncio.create_task(self.broadcast({"type": "status", "data": status}))

    async def send_command_safely(self, cmd_list):
        if not self.serial_transport: return
        for cmd in cmd_list:
            try:
                # Timeout für Flusskontrolle
                await asyncio.wait_for(self.ok_received.wait(), timeout=2.0)
            except asyncio.TimeoutError:
                print(f"⚠️ Timeout: Kein 'ok' für '{cmd}', erzwinge Freigabe...")
                self.ok_received.set()

            self.ok_received.clear()
            clean_cmd = cmd.strip() + "\n"
            self.serial_transport.write(clean_cmd.encode('ascii'))
            print(f"Python -> GRBL: {clean_cmd.strip()}")
            # Kurze Pause für Controller-Verarbeitung
            await asyncio.sleep(0.05)

    async def status_poller(self):
        """Fragt alle 200ms den Status ab."""
        while True:
            if self.serial_transport:
                try:
                    self.serial_transport.write(b"?")
                except: pass
            await asyncio.sleep(0.2) 

    async def ws_handler(self, websocket):
        """Behandelt eingehende WebSocket-Verbindungen vom Blazor-Frontend."""
        print(f"DEBUG: Neuer Client verbunden: {websocket.remote_address}")
        self.connected_clients.add(websocket)
        
        try:
            async for message in websocket:
                try:
                    data = json.loads(message)
                    if "command" in data:
                        raw_cmd = data["command"].strip()
                        
                        # Spezial-Befehl: RESET
                        if raw_cmd == "RESET":
                            self.serial_transport.write(b"\x18")
                            self.ok_received.set()
                            continue
                        
                        # GRBL 0.9 Jogging Workaround (Übersetzung von $J= in G91)
                        if raw_cmd.startswith("$J="):
                            match = re.search(r"([XYZ])\s*([-+]?\d*\.?\d+)", raw_cmd)
                            f_match = re.search(r"F\s*(\d+)", raw_cmd)
                            if match and f_match:
                                ax, val, f = match.group(1), match.group(2), f_match.group(1)
                                # Führt Jogging als relative Bewegung aus
                                asyncio.create_task(self.send_command_safely(["G91", f"G1{ax}{val}F{f}", "G90"]))
                        else:
                            # Normaler G-Code oder System-Befehl
                            asyncio.create_task(self.send_command_safely([raw_cmd]))
                            
                except json.JSONDecodeError:
                    print("ERROR: Ungültiges JSON vom Client")
                except Exception as e:
                    print(f"ERROR bei Befehlsverarbeitung: {e}")

        except (ConnectionClosedOK, ConnectionClosedError):
            print(f"DEBUG: Verbindung getrennt ({websocket.remote_address}).")
        finally:
            # Sauber aus dem Set entfernen
            if websocket in self.connected_clients:
                self.connected_clients.remove(websocket)

class SerialReader(asyncio.Protocol):
    def __init__(self, callback):
        self.callback = callback
        self.buffer = b""

    def connection_made(self, transport):
        print(f"✅ Seriell verbunden an {SERIAL_PORT}")
        transport.write(b"\x18") # Soft Reset bei Verbindung
        # $10=3 sorgt dafür, dass GRBL MPos und WPos im Statusbericht sendet
        asyncio.get_event_loop().call_later(1.5, lambda: transport.write(b"$10=3\n"))

    def data_received(self, data):
        self.buffer += data
        while b'\n' in self.buffer:
            line, self.buffer = self.buffer.split(b'\n', 1)
            try:
                decoded = line.decode('ascii', errors='ignore')
                self.callback(decoded)
            except: pass

async def main():
    worker = CortexWorker()
    loop = asyncio.get_event_loop()
    try:
        transport, _ = await serial_asyncio.create_serial_connection(
            loop, lambda: SerialReader(worker.handle_serial_data), 
            SERIAL_PORT, baudrate=BAUD_RATE
        )
        worker.serial_transport = transport
        
        # Hintergrund-Tasks
        asyncio.create_task(worker.status_poller())
        
        # WebSocket Server
        async with websockets.serve(worker.ws_handler, "0.0.0.0", WS_PORT):
            print(f"🚀 Worker bereit auf Port {WS_PORT}")
            await asyncio.Future()
    except Exception as e:
        print(f"❌ Kritischer Fehler: {e}")

if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        print("\nWorker gestoppt.")