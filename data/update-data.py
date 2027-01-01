"""Rebuilds the embedded vendor and port lists.

Usage: python data/update-data.py <oui.csv> <service-names-port-numbers.csv>
Sources: https://standards-oui.ieee.org/oui/oui.csv
         https://www.iana.org/assignments/service-names-port-numbers/service-names-port-numbers.csv
"""
import csv
import gzip
import pathlib
import sys

here = pathlib.Path(__file__).parent


def write(name, rows):
    with gzip.GzipFile(here / name, "wb", mtime=0) as f:
        f.write("\n".join(f"{k}\t{v}" for k, v in sorted(rows.items())).encode())
    print(name, len(rows))


with open(sys.argv[1], encoding="utf-8", newline="") as f:
    write("oui.txt.gz", {r["Assignment"]: " ".join(r["Organization Name"].split()) for r in csv.DictReader(f)})

ports = {}
with open(sys.argv[2], encoding="utf-8", newline="") as f:
    for r in csv.DictReader(f):
        port = r["Port Number"]
        if r["Service Name"] and r["Transport Protocol"] == "tcp" and port.isdigit():
            ports.setdefault(int(port), r["Service Name"])
write("ports.txt.gz", ports)
