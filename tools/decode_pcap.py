"""Decode a USBPcap capture of the CanoScan 4200F into a readable command log.

Pairs each control SETUP with its completion and prints one line per vendor
request: direction, wValue (driver "req"), wIndex, wLength and data bytes.
Bulk transfers are summarized with their length and first bytes.

Usage: python -I decode_pcap.py <capture.pcap> [device_address] > out.txt
"""
import json
import subprocess
import sys

TSHARK = r"C:\Program Files\Wireshark\tshark.exe"

FIELDS = [
    "frame.number", "frame.time_relative", "usb.device_address", "usb.transfer_type",
    "usb.endpoint_address", "usb.irp_info.direction", "usb.usbpcap_header_len",
    "usb.bmRequestType", "usb.setup.bRequest", "usb.setup.wValue", "usb.setup.wIndex",
    "usb.setup.wLength", "usb.data_len", "usb.data_fragment", "usb.capdata", "usb.control_stage",
    "usb.control.Response",
]


def rows(path, addr):
    cmd = [TSHARK, "-r", path, "-Y", f"usb.device_address=={addr}", "-T", "fields",
           "-E", "separator=\t", "-E", "occurrence=f"]
    for f in FIELDS:
        cmd += ["-e", f]
    out = subprocess.run(cmd, capture_output=True, text=True, check=True).stdout
    for line in out.splitlines():
        yield dict(zip(FIELDS, line.split("\t")))


def hexdata(r):
    return (r.get("usb.control.Response") or r.get("usb.data_fragment") or r.get("usb.capdata") or "").replace(":", "")


def main():
    path = sys.argv[1]
    addr = sys.argv[2] if len(sys.argv) > 2 else "4"
    pending = None  # last control SETUP waiting for completion
    for r in rows(path, addr):
        t = float(r["frame.time_relative"] or 0)
        ttype = r["usb.transfer_type"]
        to_host = r["usb.irp_info.direction"] == "0x01"
        if ttype == "0x02":  # control
            if r["usb.bmRequestType"]:
                pending = r
                if r["usb.bmRequestType"] == "0x40":  # OUT: data travels with the setup
                    print(f"{t:10.4f} W req={int(r['usb.setup.wValue'], 0):#04x} "
                          f"idx={int(r['usb.setup.wIndex'], 0):#06x} len={r['usb.setup.wLength']:>3} "
                          f"bReq={r['usb.setup.bRequest']} data={hexdata(r)}")
            elif to_host and pending is not None:
                s = pending
                pending = None
                if s["usb.bmRequestType"] == "0xc0":
                    print(f"{t:10.4f} R req={int(s['usb.setup.wValue'], 0):#04x} "
                          f"idx={int(s['usb.setup.wIndex'], 0):#06x} len={s['usb.setup.wLength']:>3} "
                          f"bReq={s['usb.setup.bRequest']} data={hexdata(r)}")
                elif s["usb.bmRequestType"] == "0x80":
                    print(f"{t:10.4f} STD GET_DESCRIPTOR wValue={s['usb.setup.wValue']}")
        elif ttype == "0x03":  # bulk
            d = hexdata(r)
            ep = r["usb.endpoint_address"]
            if (ep == "0x02" and not to_host and d) or (ep == "0x81" and to_host):
                n = len(d) // 2
                print(f"{t:10.4f} BULK ep={ep} len={n} head={d[:64]}")


if __name__ == "__main__":
    main()
