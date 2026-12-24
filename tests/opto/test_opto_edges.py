"""coen_rigs.opto: the edges of the opto rules that a mutation run found untested."""

import math

import pytest

from coen_rigs import opto
from test_opto import _task  # pyright: ignore[reportPrivateUsage]


@pytest.mark.parametrize("lead", [math.inf, -math.inf, math.nan])
def test_a_lead_that_is_not_finite_is_refused_in_words(lead):
    assert opto.lead_step_problem(lead) == "optogenetics.laserToStimulusSeconds must be a finite number"


def test_a_lead_a_fraction_of_a_millisecond_off_a_step_is_refused_and_a_float_s_rounding_is_not():
    assert "whole number of 0.05 s steps" in opto.lead_step_problem(0.0502)
    assert opto.lead_step_problem(0.1 + 0.05) == ""  # 0.15000000000000002


def test_the_furthest_lead_is_allowed():
    assert opto.lead_step_problem(opto.MAX_LEAD_SECONDS) == "" and opto.lead_step_problem(-1.0) == ""


@pytest.mark.parametrize("window", [True, math.inf, "2"])
def test_a_window_that_is_not_a_finite_number_is_no_window(window):
    combination = {"trialStructure": {"stimulusToResponseWindowSeconds": [0.5], "responseWindowSeconds": [window]}}
    assert opto.outcome_cap_seconds([combination]) is None


def test_an_empty_list_is_refused_as_several_are():
    with pytest.raises(ValueError, match="trialStructure.responseWindowSeconds has 0 entries"):
        opto.outcome_cap_seconds([{"trialStructure": {"responseWindowSeconds": []}}])


def test_one_combination_without_a_window_leaves_no_outcome_cap():
    windowed = {"trialStructure": {"stimulusToResponseWindowSeconds": [0.5], "responseWindowSeconds": [1.5]}}
    assert opto.outcome_cap_seconds([windowed]) == 2.25
    assert opto.outcome_cap_seconds([windowed, {"trialStructure": {"stimulusToResponseWindowSeconds": [0.5]}}]) is None


def _combination(window, weight=1, iti=3.0, lead=0.0, laser_end="outcome", duration=None):
    return {"weight": weight, "trialStructure": {"itiMinSeconds": iti, "stimulusToResponseWindowSeconds": 0.0, "responseWindowSeconds": window},
            "optogenetics": {"laserEnd": laser_end, "laserToStimulusSeconds": lead, "laserDurationSeconds": duration}}


def test_with_every_combination_weighted_zero_there_is_no_laser_to_limit():
    limit = opto.laser_limit([_combination(1.0, weight=0)], opto.OptoDevice.ZAPIT_BONSAI, opto.BankTiming.none())
    assert (limit.ok, limit.limit_seconds) == (True, math.inf)


def test_the_outcome_cap_comes_from_the_weighted_combinations_alone():
    # A weight-0 combination's long window does not lengthen the cap the drawn ones are held to.
    limit = opto.laser_limit([_combination(1.0), _combination(10.0, weight=0)], opto.OptoDevice.ZAPIT_BONSAI, opto.BankTiming.none())
    assert limit.ok and limit.laser_seconds == pytest.approx(1.25)


def test_a_weight_zero_combination_is_held_to_its_own_limit_less_the_overhead():
    # Its own trial end plus interval, 2.6 s, less the 0.25 s Zapit needs after a laser: 2.35 s, under the 2.4 s laser.
    rows = [_combination(5.0, laser_end="duration", duration=2.4),
            _combination(0.0, weight=0, iti=2.6, laser_end="duration", duration=2.4)]
    limit = opto.laser_limit(rows, opto.OptoDevice.ZAPIT_BONSAI, opto.BankTiming.none())
    assert not limit.ok and limit.problem.startswith("optogenetics.laserDurationSeconds (2.4 s) must be at most 2.35 s")


def test_a_laser_a_little_over_the_limit_across_combinations_is_refused():
    # Any combination may follow any: the shortest trial end (1 s) plus the shortest interval (1 s), less 0.25 s, is 1.75 s.
    rows = [_combination(5.0, iti=1.0, laser_end="duration", duration=1.8), _combination(1.0, iti=5.0, laser_end="duration", duration=1.8)]
    limit = opto.laser_limit(rows, opto.OptoDevice.ZAPIT_BONSAI, opto.BankTiming.none())
    assert (limit.ok, limit.limit_seconds) == (False, pytest.approx(1.75))


def _rules(**values):
    task = _task(**values)
    return opto.optogenetics_problems(task, [task])


def test_the_trigger_may_come_up_to_the_response_window_s_close():
    # The window opens 0.5 s after the stimulus and runs 2 s: a trigger 2.2 s after the stimulus is inside it, 3 s is not.
    assert _rules(device="none", lead=-2.2) == []
    assert _rules(device="none", lead=-3.0) == [
        "optogenetics.laserToStimulusSeconds (-3 s) puts the trigger more than 2.5 s after stimulus onset, past the response window"]


def test_without_a_device_only_the_lead_is_checked():
    # A stimulusOff laser the cap would cut short is a device's problem: none plays no laser.
    assert _rules(device="none", end="stimulusOff", stimulus=2.5) == []


def test_outcome_without_a_window_is_one_problem():
    assert _rules(end="outcome", window=None) == [
        "optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds: the laser's cap is derived from it"]


def test_a_stimulus_off_laser_triggered_as_the_stimulus_goes_off_is_refused():
    assert _rules(end="stimulusOff", stimulus=1.0, lead=-1.0)[0].startswith(
        "optogenetics.laserToStimulusSeconds (-1 s) triggers the laser 1 s after stimulus onset, when the stimulus (1 s) is already off")


@pytest.mark.parametrize("key", ["itiMinSeconds", "stimulusToResponseWindowSeconds", "responseWindowSeconds"])
def test_an_infinite_timing_leaves_no_zapit_trial_buffer(key):
    combination = _combination(2.0)
    combination["trialStructure"][key] = math.inf
    seconds, why = opto.zapit_trial_seconds([combination], 0.25)
    assert seconds == 0.0 and why == f"trialStructure.{key}: it is inf, not a number, so the task's Zapit trial buffer cannot be worked out"
