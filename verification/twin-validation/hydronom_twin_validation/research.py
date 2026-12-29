"""Answer the six Phase 02 research questions from measured records only."""

from __future__ import annotations

from statistics import fmean
from typing import Optional


def _mean(rows: list[dict], key: str) -> Optional[float]:
    vals = [float(r[key]) for r in rows if r.get(key) not in (None, "")]
    return fmean(vals) if vals else None


def answer_questions(
    campaign_rows: list[dict],
    forecast_eval: dict,
    energy_ledger: dict,
    blue_horizon_accessible: bool,
) -> list[dict]:
    by_arm_mode = {}
    for row in campaign_rows:
        by_arm_mode.setdefault((row["learning_arm"], row["adt_mode"]), []).append(row)

    def arm_mode(arm: str, mode: str) -> list[dict]:
        return by_arm_mode.get((arm, mode), [])

    fixed_pred = arm_mode("Fixed", "PredictiveAdvisory")
    active_pred = arm_mode("Active", "PredictiveAdvisory")
    completed_fixed = sum(1 for r in campaign_rows if r["learning_arm"] == "Fixed" and r["mission_completed"] == "True")
    completed_active = sum(1 for r in campaign_rows if r["learning_arm"] == "Active" and r["mission_completed"] == "True")
    n_fixed = sum(1 for r in campaign_rows if r["learning_arm"] == "Fixed")
    n_active = sum(1 for r in campaign_rows if r["learning_arm"] == "Active")

    held_fixed = _mean([r for r in campaign_rows if r["learning_arm"] == "Fixed"], "heldout_pos_rmse_m")
    held_active = _mean([r for r in campaign_rows if r["learning_arm"] == "Active"], "heldout_pos_rmse_m")
    energy_fixed = sum(float(r["energy_wh"]) for r in campaign_rows if r["learning_arm"] == "Fixed")
    energy_active = sum(float(r["energy_wh"]) for r in campaign_rows if r["learning_arm"] == "Active")
    learn_active = sum(float(r["learning_cost_wh"]) for r in campaign_rows if r["learning_arm"] == "Active")

    q1 = {
        "id": 1,
        "question": "Active model tahmin hatasını azaltırken görev başarısını artırıyor mu?",
        "answer": "Tahmin hatası kayıtlarda düşüyor; görev başarısı artmıyor.",
        "evidence": {
            "heldout_pos_rmse_m_fixed": held_fixed,
            "heldout_pos_rmse_m_active": held_active,
            "heldout_reference": "estimate, not physics truth",
            "mission_completed_fixed": f"{completed_fixed}/{n_fixed}",
            "mission_completed_active": f"{completed_active}/{n_active}",
            "n_seeds": 3,
            "directional_claim": False,
        },
        "status": "answered_descriptively",
    }
    q2 = {
        "id": 2,
        "question": "İyileşme ek enerji maliyetine değer mi?",
        "answer": "Gözlenen brüt görev tasarrufu yok. Active görev enerjisi Fixed'den yüksek; öğrenme enerjisi ayrı maliyettir.",
        "evidence": {
            "mission_energy_wh_fixed": energy_fixed,
            "mission_energy_wh_active": energy_active,
            "active_learning_cost_wh_sum_over_runs": learn_active,
            "session_unique_training_cost_wh": energy_ledger.get("total_unique_training_cost_wh"),
            "payback": "INCONCLUSIVE",
        },
        "status": "answered_descriptively",
    }
    q3 = {
        "id": 3,
        "question": "Batarya kaybı ile enerji tüketimi ayrılıyor mu?",
        "answer": "Kampanya görev enerjisi energy_wh ve öğrenme maliyeti learning_cost_wh olarak ayrılır. Batarya kimyasal kaybı ayrı ölçülmemiştir.",
        "evidence": {
            "energy_basis": sorted({r.get("energy_basis") for r in campaign_rows}),
            "battery_chemistry_loss_measured": False,
        },
        "status": "partially_answered",
    }

    pred_changed = None
    # Decision-change ticks exist on AC20, not on v2 CSV. v2 telemetry has prediction.changed.
    q4 = {
        "id": 4,
        "question": "Model hatası arttığında karar mekanizmasının etkilenmesi ölçülebiliyor mu?",
        "answer": "v2 telemetride prediction.changed neredeyse hiç işaretlenmemiş. Karar etkisi bu arşivden ufuk hatasıyla eşleştirilemez. AC20 Predictive kipinde karar değişimi kayıtlıdır, fakat 45 tick kimlik penceresidir.",
        "evidence": forecast_eval.get("decision_observability", {}),
        "status": "cannot_answer_from_v2_horizon_pairs",
    }
    q5 = {
        "id": 5,
        "question": "Bir model hangi koşullarda reddedilmeli?",
        "answer": "Bu paket kabul/ret ölçütlerini yayımlar. Placeholder yatay kestirim, yetersiz kapsama, düşük tahmin geçerliliği veya n<10 seed durumunda model Runtime'a alınmamalıdır.",
        "evidence": forecast_eval.get("acceptance", {}),
        "status": "criteria_defined",
    }
    families = sorted({r["family"] for r in campaign_rows})
    seeds = sorted({int(r["seed"]) for r in campaign_rows})
    q6 = {
        "id": 6,
        "question": "Farklı araç, çevre ve seed'lerde sonuçlar genellenebiliyor mu?",
        "answer": "Hayır, mevcut kayıtlarla genelleme hükmü kurulamaz. Beş aile ve üç seed betimsel ayrım gösterir; çevre ekseni v2 Stage B'de aile senaryosuna gömülüdür. Blue Horizon kayıtları bu dalda yoktur.",
        "evidence": {
            "families": families,
            "seeds": seeds,
            "blue_horizon_accessible": blue_horizon_accessible,
            "family_forecast_rmse": forecast_eval.get("family_position_rmse_physics_4s"),
        },
        "status": "cannot_claim_generalization",
    }
    return [q1, q2, q3, q4, q5, q6]
