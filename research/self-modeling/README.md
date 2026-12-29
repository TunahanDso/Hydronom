# PROMETHEUS — MAVERA self-modeling prototype

Research question: which dynamic parameters of a MAVERA-class vehicle can be
identified from **known control inputs** and **measured motion observations**?

This package is independent of Intelligence Lab. It does not rewrite P04/P05
learners. P04 fits acceleration models from measured applied wrench. P05 asks
whether learning improves mission energy. This prototype asks which of seven
parameters are separately identifiable, including scale ambiguity when force
units are unknown.

## Parameters

1. Effective mass
2. Linear drag
3. Quadratic drag
4. Yaw inertia
5. Yaw damping
6. Actuator response lag
7. Energy consumption coefficient

## Methods

- Batch least squares (`bls`)
- Recursive least squares (`rls`)
- Huber robust regression (`huber`)
- Instrumental variables (`iv`) as the closed-loop comparison method

## Run

From `research/self-modeling`:

```sh
python -m pip install -r requirements.txt
python -m unittest discover -s tests -v
python -m hydronom_self_modeling synth --case open_loop_pe --method bls --noise 0
python -m hydronom_self_modeling sil --method bls
python -m hydronom_self_modeling campaign --output results
```

On Linux use `python3` if `python` is absent.

## Evidence rules

- Synthetic and SIL results are stored separately.
- Unmeasured values are JSON `null` or empty CSV cells, never zero.
- SIL identification uses estimated pose (`estX`, `estY`, `estYawDeg`) and
  commands (`desiredFx`, `desiredTz`). Simulator truth pose is not an input.
- Body rates are reconstructed by finite differences because the archived
  exporter does not log `surge_mps` / `yaw_rad_s`.
- Profile mass and drag are CAD/assumption values, not parameter truth.

## Repository guard

`scripts/check-repository.ps1` currently allows tracked `*.py` files only under
`research/intelligence-lab/(hydronom_intelligence|tests)/`. Python files in
`research/self-modeling/` will fail that guard. This package does not weaken
the guard. Extending the allowlist is a coordinator decision.

## Hardware

No physical motion, motor test, or firmware operation is performed.
