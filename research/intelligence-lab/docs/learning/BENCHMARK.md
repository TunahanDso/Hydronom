# Package 04 • offline reproduction

Run inside research/intelligence-lab with Python 3.11+ and NumPy 2.3.5 (learning extra).
Use a disposable output directory. No Runtime calls. All commands below use generated data.

```sh
python -m unittest discover -s tests
python -m hydronom_intelligence dataset reference --output a.json
python -m hydronom_intelligence dataset reference --seed 100 --split test --output b.json
python -m hydronom_intelligence dataset inspect --input a.json
python -m hydronom_intelligence dataset validate --input a.json
python -m hydronom_intelligence identify observability --input a.json
python -m hydronom_intelligence identify fit --input a.json --axis surge
python -m hydronom_intelligence identify fit --input a.json --axis yaw
python -m hydronom_intelligence identify fit --input a.json --axis actuator
python -m hydronom_intelligence identify evaluate --input a.json --test b.json
python -m hydronom_intelligence identify compare --input a.json --test b.json
python -m hydronom_intelligence learning replay --input a.json --method ekf
python -m hydronom_intelligence learning export --input a.json --test b.json --session synthetic --db offline.sqlite
python -m hydronom_intelligence learning benchmark --seeds 1 --output pilot.json
python -m hydronom_intelligence learning benchmark --seeds 10 --output full.json
```

## Synthetic campaign

13 cases × 2 noise levels × 10 seed pairs × 8 methods = 2,080 evaluations. Each system
uses 401 points, normally 50 ms apart. Same plant and disturbance case, different excitation
and noise in test (seed + 100). This is within-case validation, not transfer to new platforms.
One still case per noise/seed has no applied excitation, leaving 240 scored records per method.
The fixed reference is also masked there to keep comparison support identical.
Median held-out acceleration RMSE in m/s². Noise is speed SD in m/s. Timings are local medians
including design preparation, not real-time deadlines.

|Method|SD 0|SD .005|Invalid physical bounds among scored|Fit ms|
|---|---:|---:|---:|---:|
|Fixed|.245507|.279012|n/a|.712|
|OLS|.042788|.151318|21|.828|
|WLS|.042788|.151318|21|.649|
|Ridge|.042787|.151318|21|.569|
|RLS|.042788|.151318|21|5.357|
|Forgetting RLS|.060480|.156509|57|5.322|
|Huber|.042789|.151334|14|1.531|
|EKF|.052558|.152267|0|10.898|

Equal default residual weights explain WLS matching OLS. Positivity is built into EKF.
A physically invalid regression can still predict acceleration and is scored, but export
rejects it. No statistical superiority claim. Seed 0, noiseless base OLS returns 10 kg,
2 kg/s, 0.7 kg/m, yaw inertia 3 kg m² and actuator gain 1.2, lag .10 s, time constant .35 s.
For a mid-record jump from 10 to 12.5 kg, batch OLS returns 11.18084 kg, illustrating bias.
Euler discretization is shared by the reference assumptions and regression. Near-exact
noiseless recovery is a numerical test only. No claims of precise field identification.

The runs array includes parameters, decimated residuals and recursive coefficient curves.
Performance is separated because timing varies. state_bytes counts numeric state only.
Prequential replay uses the current input and prior parameters, then scores the measured
interval label and updates. --onset is an optional labeled change interval after warmup.
False positives are alarm fractions before onset, missed_change is a single-trace indicator.
Recovery requires ten consecutive small residuals. Old-window MAE increase is a retention proxy.
Held-input validation integrates body speed or yaw rate at 0.1/0.25/0.5/1/2/5 seconds.
Conditional mode in the Python API uses recorded future inputs and is separately labeled.
Integrated displacement is relative and scalar. No 3D position, depth, altitude or calibrated
interval coverage. SVD diagnoses local design conditioning, not a global structural proof.

## Separate SIL evidence

Pinned Gemini stage B CSV, see GEMINI.md. The three arms each completed 45/45.
Mean reported held-out position RMSE in metres: Fixed 0.947627, Passive 0.877884,
Active 0.510404. These are upstream summary means, not Python results. Run
`python -m hydronom_intelligence dataset inspect --input campaign_runs.csv` on the exact CSV.
No fitting on summary rows and no attribution of prediction changes to mission improvement.
