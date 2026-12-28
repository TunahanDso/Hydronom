"""Offline lifecycle subcommands."""
import argparse
import json
import sqlite3
import sys
from pathlib import Path
from .data import load
from .evidence import AC20
from .registry import Registry,canonical
from .ledger import ledger,pilot_energy
from .planning import plan
from .lifecycle import compare_models,validate,drift,compatibility


def main(argv):
    parser = argparse.ArgumentParser(prog='hydronom-lab '+argv[0])
    commands = {'model':['register','list','inspect','compare','validate','drift','compatibility'],
                'energy':['amortization'],'experiment':['plan']}
    parser.add_argument('command',choices=commands[argv[0]])
    parser.add_argument('--input',type=Path)
    parser.add_argument('--db',default='lab.sqlite')
    parser.add_argument('--sha')
    parser.add_argument('--run')
    parser.add_argument('--pilot',type=Path)
    args = parser.parse_args(argv[1:])
    try:
        cmd = args.command
        data = json.loads(args.input.read_text(encoding='utf-8-sig')) if args.input else None
        if data is not None:
            canonical(data)
        rows = None
        if args.pilot:
            rows,issues,inputs = load(args.pilot)
            if issues or list(inputs.values())!=[AC20]:
                raise ValueError('expected original AC20 CSV')
        if cmd=='register':
            result = Registry(args.db).register(data,args.run)
        elif cmd=='list':
            result = Registry(args.db).inventory()
        elif cmd=='inspect':
            result = Registry(args.db).inspect(args.sha)
        elif cmd=='plan':
            result = plan(data,rows)
        elif cmd=='amortization':
            if rows is not None and data is not None:
                raise ValueError('choose pilot or ledger')
            result = pilot_energy(rows) if rows is not None else ledger(data)
        else:
            result = {'compare':compare_models,'validate':validate,'compatibility':compatibility,'drift':drift}[cmd](data)
        print(json.dumps(result,indent=2,allow_nan=False))
        return 0
    except (ValueError,KeyError,TypeError,AttributeError,IndexError,OverflowError,OSError,sqlite3.Error) as e:
        print(json.dumps({'error':str(e)}),file=sys.stderr)
        return 2
