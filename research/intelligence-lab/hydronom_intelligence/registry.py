"""Append-only research evidence. No active model pointer or Runtime calls."""
import hashlib
import json
import math
import re
import sqlite3
from contextlib import closing


def numeric(v, minimum=0):
    if type(v) not in (int,float) or not math.isfinite(v) or v < minimum:
        raise ValueError('invalid measurement')
    return v


def identity(v):
    if not isinstance(v,str) or not v.strip():
        raise ValueError('missing identity')
    return v


def digest(v):
    if not re.fullmatch('[0-9a-fA-F]{64}',identity(v)):
        raise ValueError('full SHA-256 required')
    return v.lower()


def canonical(value):
    return json.dumps(value,sort_keys=True,ensure_ascii=False,allow_nan=False,separators=(',',':'))


def encode(record):
    r = dict(record)
    expected = r.pop('ArtifactSha256',None)
    for k in ('ModelId','ModelVersion','VehicleId','VehicleFamily'):
        identity(r[k])
    for k in ('ModelHashSha256','ProfileHashSha256'):
        digest(r[k])
    if r.get('ParentModelHashSha256') is not None:
        if digest(r['ParentModelHashSha256'])==digest(r['ModelHashSha256']):
            raise ValueError('self parent')
    for k in ('TrainingSessionId','DatasetId'):
        if r.get(k) is not None:
            identity(r[k])
    if r.get('SourceCommitSha') is not None and not re.fullmatch('[0-9a-fA-F]{40}',r['SourceCommitSha']):
        raise ValueError('source commit')
    if not isinstance(r['Parameters'],dict) or not r['Parameters']:
        raise ValueError('parameters required')
    for k,v in r['Parameters'].items():
        identity(k)
        numeric(v,-math.inf)
        identity(r['ParameterUnits'][k])
    for k,v in (r.get('ParameterUncertainty') or {}).items():
        if k not in r['Parameters']:
            raise ValueError('unknown parameter')
        numeric(v)
    for k in ('LearningCostWh','TrainingDurationSec'):
        if r.get(k) is not None:
            numeric(r[k])
    for k in ('ValidationMetrics','TrainingConditions','OperatingEnvelope'):
        if r.get(k) is not None and not isinstance(r[k],dict):
            raise ValueError(k)
    payload = canonical(r)
    sha = hashlib.sha256(payload.encode()).hexdigest()
    if expected is not None and digest(expected)!=sha:
        raise ValueError('artifact integrity mismatch')
    return sha,payload


class Registry:
    def __init__(self,path):
        self.path = path
        with closing(sqlite3.connect(path)) as db:
            db.executescript("""
            CREATE TABLE IF NOT EXISTS artifact(
              sha TEXT PRIMARY KEY, model TEXT, version TEXT, payload TEXT,
              UNIQUE(model,version));
            CREATE TABLE IF NOT EXISTS usage(
              sha TEXT REFERENCES artifact(sha), run TEXT, PRIMARY KEY(sha,run));
            CREATE TRIGGER IF NOT EXISTS immutable BEFORE UPDATE ON artifact
              BEGIN SELECT RAISE(ABORT,'immutable'); END;
            CREATE TRIGGER IF NOT EXISTS permanent BEFORE DELETE ON artifact
              BEGIN SELECT RAISE(ABORT,'immutable'); END;
            """)

    def register(self,record,run=None):
        sha,payload = encode(record)
        with closing(sqlite3.connect(self.path)) as db, db:
            db.execute('PRAGMA foreign_keys=ON')
            db.execute('INSERT INTO artifact VALUES(?,?,?,?) ON CONFLICT(sha) DO NOTHING',
                       (sha,record['ModelId'],record['ModelVersion'],payload))
            if run is not None:
                db.execute('INSERT OR IGNORE INTO usage VALUES(?,?)',(sha,identity(run)))
        return self.inspect(sha)

    def inspect(self,sha):
        sha = digest(sha)
        with closing(sqlite3.connect(self.path)) as db:
            row = db.execute('SELECT payload,model,version FROM artifact WHERE sha=?',(sha,)).fetchone()
            if not row:
                raise ValueError('unknown artifact')
            record = json.loads(row[0])
            if encode(record)!=(sha,row[0]) or row[1:]!=(record['ModelId'],record['ModelVersion']):
                raise ValueError('corrupt record')
            runs = [x[0] for x in db.execute('SELECT run FROM usage WHERE sha=? ORDER BY run',(sha,))]
            return dict(artifact=dict(record,ArtifactSha256=sha),run_ids=runs)

    def inventory(self):
        with closing(sqlite3.connect(self.path)) as db:
            return [self.inspect(x[0]) for x in db.execute('SELECT sha FROM artifact ORDER BY sha')]
