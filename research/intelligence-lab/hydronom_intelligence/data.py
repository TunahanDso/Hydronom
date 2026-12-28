import csv
import io
import json
import math
import re
from collections import Counter, defaultdict
from hashlib import sha256
from datetime import datetime

ARMS = ('Fixed', 'Passive', 'Active')
MODES = ('Disabled', 'Shadow', 'PredictiveAdvisory')
CONTEXT = 'experiment_id family vehicle_id profile_digest scenario_id scenario_digest seed initial_state environment env_current_east_mps env_current_north_mps env_wind_north_mps timestep budget sensor_profile provenance split'.split()
VERSION = ['git_commit_sha', 'runtime_version']
TEXT = set(CONTEXT + VERSION + ['run_id','learning_arm','adt_mode','model_hash','terminal_status','training_set','evaluation_set']) - set('seed timestep budget env_current_east_mps env_current_north_mps env_wind_north_mps'.split())
BOOL = set('passed fallback_to_nominal invariants_ok adt_contract_ok model_bound within_thresholds mission_completed'.split())
ALIASES = dict(zip(
    'LearningArm AdtMode Seed Family ActiveTwinModelHash PositionRmseM VelocityRmseMps WrappedHeadingErrorDeg PredictionAccuracy EnergyWh LearningCostWh P99DecisionLatencyMs EnvCurrentEastMps EnvCurrentNorthMps EnvWindNorthMps Passed Completed MissionProgressRatio DistanceTraveledM FinalDistanceToTargetM MeanCrossTrackErrorM DecisionChangeTicks HoldPositionTicks'.split(),
    'learning_arm adt_mode seed family model_hash pos_rmse_m vel_rmse_mps yaw_rmse_deg pred_accuracy energy_wh learning_cost_wh p99_ms env_current_east_mps env_current_north_mps env_wind_north_mps passed mission_completed mission_progress_ratio distance_traveled_m final_dist_m mean_xte_m decision_change_ticks hold_position_ticks'.split(), strict=True))
ALIASES.update(energyConsumedWh='energy_wh', totalPathLengthM='distance_traveled_m',
               randomSeed='seed', softwareVersion='runtime_version', missionDurationSec='duration_s',
               missionCompleted='mission_completed', simulationElapsedSeconds='simTimeSec',
               simTimeSec='simTimeSec', sequence='tick', domainTimestampUtc='timestamp', activeTwinModelHash='model_hash',
               meanCrossTrackErrorM='mean_xte_m', finalDistanceToTargetM='final_dist_m')
NUM = set('seed timestep budget env_current_east_mps env_current_north_mps env_wind_north_mps runtime_pid hydrust_pid learned_mass_kg learned_izz learned_drag_x learned_drag_z learned_sail_scale pos_rmse_m vel_rmse_mps yaw_rmse_deg pred_accuracy uncertainty energy_wh propulsion_wh servo_wh avionics_wh learning_cost_wh p99_ms mission_progress_ratio distance_traveled_m final_dist_m mean_xte_m decision_change_ticks hold_position_ticks duration_s collision_count waypoints_total waypoints_completed total_ticks max_cross_track_error_m control_variability_rms remaining_battery_wh'.split())


def number(v, decimal='.'):
    s = str(v).strip()
    if not re.fullmatch(r'[+-]?\d+(?:' + re.escape(decimal) + r'\d+)?(?:[eE][+-]?\d+)?', s):
        raise ValueError('invalid or ambiguous number')
    if re.fullmatch(r'[+-]?\d+', s):
        return int(s)
    n = float(s.replace(',', '.'))
    if not math.isfinite(n):
        raise ValueError('non-finite')
    return n


def normalize(obj, decimal='.'):
    if not isinstance(obj, dict):
        raise ValueError('expected object')
    out = {}
    for k, v in obj.items():
        name = ALIASES.get(k, re.sub(r'(?<!^)(?=[A-Z])', '_', k).lower())
        if name in out:
            raise ValueError('duplicate field ' + name)
        if v is None or v == '':
            out[name] = None
            continue
        if name in BOOL:
            if str(v).lower() not in ('true','false'):
                raise ValueError('invalid ' + name)
            v = str(v).lower() == 'true'
        elif name in NUM:
            try:
                v = number(v, decimal)
            except ValueError as e:
                raise ValueError('invalid ' + name) from e
        elif name in TEXT and not isinstance(v, str):
            v = json.dumps(v, sort_keys=True)
        out[name] = v
    return out


def trace_errors(samples, row):
    errors = []
    prev = dt = last = None
    seen = set()
    for i, sample in enumerate(samples, 1):
        s = normalize(sample)
        for k in ('crossTrackErrorM','energyStepWh','estX','estY','truth','prediction'):
            if sample.get(k) is not None and type(sample[k]) not in (int,float):
                errors.append(f'{i}: invalid {k}')
        tick = s.get('tick')
        if type(tick) is not int or tick < 0:
            errors.append(f'{i}: missing/invalid tick')
        elif tick in seen:
            errors.append(f'{i}: duplicate tick')
        elif last is not None and tick != last + 1:
            errors.append(f'{i}: tick gap/order')
        seen.add(tick)
        last = tick
        for field in ('vehicle_id','scenario_id','run_id'):
            if row.get(field) and s.get(field, row[field]) != row[field]:
                errors.append(f'{i}: mixed {field}')
        t = s.get('simTimeSec')
        if t is None and s.get('timestamp'):
            t = datetime.fromisoformat(s['timestamp'])
            if not t.tzinfo:
                raise ValueError('timestamp needs offset')
            t = t.timestamp()
        if t is None:
            errors.append(f'{i}: missing timestamp')
            continue
        t = number(t)
        if prev is not None:
            dt = dt if dt is not None else row.get('timestep') or t-prev
            if t <= prev or not math.isclose(t-prev, dt, abs_tol=1e-6):
                errors.append(f'{i}: time order/step')
        prev = t
    return errors


def load(path, decimal='.'):
    inputs, rows, issues = {}, [], []
    root = path if path.is_dir() else path.parent

    def read(p):
        raw = p.read_bytes()
        inputs[p.relative_to(root).as_posix()] = sha256(raw).hexdigest()
        return raw.decode('utf-8-sig')

    def add(d, loc, samples=None):
        try:
            r = normalize(d, decimal if loc.lower().endswith('.csv') else '.')
            r['source'] = loc
            r['errors'] = trace_errors(samples or [], r)
            if samples is not None:
                r['samples'] = samples
            r['adt_mode'] = {'OFF':'Disabled','Predictive':'PredictiveAdvisory'}.get(r.get('adt_mode'), r.get('adt_mode'))
            rows.append(r)
        except (ValueError, TypeError, OverflowError) as e:
            issues.append([loc, str(e)])

    def unique(pairs):
        if len(dict(pairs)) != len(pairs):
            raise ValueError('duplicate JSON key')
        return dict(pairs)

    def parse(s):
        return json.loads(s, object_pairs_hook=unique, parse_constant=number, parse_float=number)

    files = sorted(path.rglob('*')) if path.is_dir() else [path]
    for p in files:
        if not p.is_file() or p.suffix.lower() not in ('.csv','.json','.ndjson','.jsonl','.log','.txt'):
            continue
        if p.name in ('events.ndjson','decisions.ndjson','telemetry.ndjson') and (p.parent/'manifest.json').exists() and path.is_dir():
            continue
        loc = p.relative_to(root).as_posix()
        try:
            raw = read(p)
            if p.suffix.lower() in ('.log','.txt'):
                from .evidence import long_line
                found = False
                for i,line in enumerate(raw.splitlines(),1):
                    if 'status=' not in line and not re.search(r'\|\s*(Fixed|Passive|Active)\s*\]',line):
                        continue
                    found = True
                    try:
                        add(long_line(line),f'{loc}:{i}')
                    except ValueError as e:
                        issues.append([f'{loc}:{i}',str(e)])
                if not found:
                    issues.append([loc,'no long mission records'])
            elif p.suffix.lower() == '.csv':
                reader = csv.reader(io.StringIO(raw), delimiter=';' if ';' in raw.partition('\n')[0] else ',', strict=True)
                header = next(reader, [])
                if not header or len(set(header)) != len(header):
                    raise ValueError('empty/duplicate header')
                for i, values in enumerate(reader, 2):
                    if len(values) != len(header):
                        issues.append([f'{loc}:{i}', 'column count'])
                    else:
                        add(dict(zip(header, values)), f'{i}@{loc}')
            elif p.suffix.lower() in ('.ndjson','.jsonl'):
                frames = [parse(line) for line in raw.splitlines()]
                summary = frames.pop() if frames and frames[-1].get('recordType') == 'mission_summary' else {}
                if not frames and not summary:
                    raise ValueError('empty trace')
                for field, key in [('activeTwinModelArm','learning_arm'),('vehicleId','vehicle_id'),
                                   ('activeTwinModelHash','model_hash')]:
                    values = {f[field] for f in frames if f.get(field)}
                    if len(values)==1 and field not in summary and key not in summary:
                        summary[key] = values.pop()
                    elif len(values)>1 and field!='activeTwinModelHash':
                        raise ValueError('mixed '+field)
                add(summary, loc, frames)
            else:
                obj = parse(raw)
                if isinstance(obj, dict) and obj.get('schemaId') == 'hydronom.run_archive.v1':
                    samples = []
                    for name in ('telemetry.ndjson','events.ndjson','decisions.ndjson','telemetry.index.bin'):
                        f = p.parent/name
                        b = f.read_bytes()
                        digest = sha256(b).hexdigest()
                        inputs[f.relative_to(root).as_posix()] = digest
                        meta = obj['files'][name]
                        if digest.lower() != meta['sha256Hex'].lower() or len(b) != meta['sizeBytes']:
                            raise ValueError('archive integrity: ' + name)
                        if name == 'telemetry.ndjson':
                            samples = [parse(line) for line in b.decode('utf-8-sig').splitlines()]
                    if len(samples) != obj['frameCount']:
                        raise ValueError('archive frame count')
                    for k in ('family','learning_arm','adt_mode','model_hash','provenance'):
                        if k in obj.get('tags',{}):
                            obj[k] = obj['tags'][k]
                    add(obj, loc, samples)
                else:
                    cells = obj if isinstance(obj, list) else obj.get('cells', [obj])
                    for i, cell in enumerate(cells, 1):
                        if not isinstance(cell, dict):
                            issues.append([f'{loc}:{i}', 'expected object'])
                            continue
                        d = dict(cell)
                        perf = d.pop('MissionPerf', {})
                        samples = d.pop('samples', None)
                        add({**d, **perf}, f'{loc}:{i}', samples)
        except (OSError, ValueError, KeyError, TypeError, AttributeError, csv.Error, OverflowError) as e:
            issues.append([loc, str(e)])
    ids = Counter(r.get('run_id') for r in rows)
    trained = {r.get('training_set') for r in rows if r.get('training_set')}
    for r in rows:
        errors = r['errors']
        for k in ('family','seed','model_hash','learning_arm','adt_mode'):
            if r.get(k) in (None,''):
                errors.append('missing ' + k)
        if type(r.get('seed')) is not int:
            errors.append('invalid seed')
        if r.get('model_hash') in ('NONE','Unknown'):
            errors.append('unavailable model')
        if r.get('timestep') == 0:
            errors.append('invalid step')
        if r.get('waypoints_completed') is not None and r.get('waypoints_total') is not None and r['waypoints_completed'] > r['waypoints_total']:
            errors.append('invalid waypoint count')
        if r.get('learning_arm') not in ARMS or r.get('adt_mode') not in MODES:
            errors.append('invalid strategy/mode')
        if r.get('run_id') and ids[r['run_id']] > 1:
            errors.append('duplicate run')
        if r.get('evaluation_set') in trained:
            errors.append('data leakage')
        for k in NUM - {'seed','env_current_east_mps','env_current_north_mps','env_wind_north_mps','learned_drag_x','learned_drag_z'}:
            if r.get(k) is not None and r[k] < 0:
                errors.append('negative ' + k)
        if (r.get('mission_progress_ratio') or 0) > 1:
            errors.append('invalid progress')
        if r.get('terminal_status') not in (None,'Unknown','unknown'):
            status = r['terminal_status']
            if status not in ('MissionCompleted','MissionFailed','MissionAborted','MissionTimeout','EnergyReserveReached','FixedTicksComplete') or r.get('mission_completed') != (status == 'MissionCompleted'):
                errors.append('invalid terminal state')
        if errors:
            issues.append([r['source'], '; '.join(errors)])
    return rows, issues, inputs


def match(rows, axis='learning_arm', levels=ARMS):
    keys = CONTEXT + VERSION + ['learning_arm','adt_mode']
    if axis in VERSION:
        keys.remove('runtime_version')
    keys.remove(axis)
    groups = defaultdict(dict)
    for r in rows:
        if not r['errors'] and r.get(axis) in levels:
            key = tuple(r.get(k) for k in keys)
            groups[key].setdefault(r[axis], []).append(r)
    pairs, gaps = [], []
    for key, group in groups.items():
        if any(len(group.get(x, [])) != 1 for x in levels):
            gaps.append(dict(context=dict(zip(keys,key)), counts={x:len(group.get(x,[])) for x in levels},
                             sources=[r['source'] for rr in group.values() for r in rr]))
        else:
            pairs.append(tuple(group[x][0] for x in levels))
    return pairs, gaps
