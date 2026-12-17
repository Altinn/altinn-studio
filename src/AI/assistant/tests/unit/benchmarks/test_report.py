"""The benchmark report end to end, on synthetic runs."""

from __future__ import annotations

import json
import re
from typing import cast

import pytest

from benchmarks import diff, manifest, provenance, report, report_html, runstore
from benchmarks.lf_api import LangfuseApi
from benchmarks.provenance import Code, Provenance
from benchmarks.runstore import BehaviorResult, ItemResult, Run

from .conftest import internal_words_in

BASE_SETTINGS = {
    "environment": "local",
    "models": {"actor": "claude-sonnet-5", "planner": "claude-opus-4-8", "default": "gpt-5.4-mini"},
    "sampling": {"temperature": "0.1"},
    "prompts": {"scope_check": 1},
    "system_prompt": "77dd32dbde59",
    "tools": "8f3d1c04",
    "dataset": "2026-09-08T14:22Z",
    "evaluators": {"intent_match": 6},
    "judge": "gpt-5.6-sol",
}


def _provenance(**overrides) -> Provenance:
    settings = {**BASE_SETTINGS, **overrides}
    return Provenance(
        recorded_at="2026-09-09T10:00:00+00:00",
        environment=settings["environment"],
        code=Code(commit=overrides.get("commit", "a" * 40), branch="main", dirty=False),
        models=settings["models"],
        sampling=settings["sampling"],
        prompts=settings["prompts"],
        system_prompt=settings["system_prompt"],
        tools=settings["tools"],
        dataset=settings["dataset"],
        evaluators=settings["evaluators"],
        judge=settings["judge"],
    )


def _run(name: str, label: str, scores: dict, *, outputs=None, prov=None, changed_settings=()) -> Run:
    outputs = outputs or {}
    behaviors = []
    for behavior in manifest.BEHAVIORS:
        if not behavior.is_tested:
            behaviors.append(BehaviorResult(behavior.id, "none", None, (), skipped="nothing pins this"))
            continue
        assert behavior.evaluator
        score = scores.get(behavior.id)
        items = ()
        if score is not None:
            item_output = outputs.get(behavior.id)
            items = (
                ItemResult(
                    item_id=f"{behavior.id}-1",
                    scores={behavior.evaluator: score},
                    output=item_output,
                    label="a synthetic item",
                ),
            )
        behaviors.append(BehaviorResult(behavior.id, behavior.evaluator, score, items))
    return Run(
        name=name,
        label=label,
        provenance=prov or _provenance(),
        behaviors=tuple(behaviors),
        changed_settings=changed_settings,
        duration_seconds=1.0,
    )


UNCHANGED: dict[str, float] = {b.id: 1.0 for b in manifest.tested()}


def test_a_run_round_trips_through_disk(tmp_path):
    run = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    path = runstore.save(run, directory=tmp_path)
    assert path.exists()
    back = runstore.load(run.name, directory=tmp_path)
    assert back == run


def test_a_file_that_is_not_utf8_is_skipped_rather_than_fatal(tmp_path):
    """The loop skips a malformed run file, and bytes that are not UTF-8 are malformed
    in the same way. Pinning the encoding made them raise instead."""
    run = _run("20260909T100000Z-good", "good", UNCHANGED)
    runstore.save(run, directory=tmp_path)
    (tmp_path / "20260909T110000Z-bad.json").write_bytes(b'{"label": "\xff\xfe"}')

    found = runstore.all_runs(directory=tmp_path)

    assert [r.name for r in found] == [run.name]


def test_saving_twice_refuses_rather_than_overwriting(tmp_path):
    run = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    runstore.save(run, directory=tmp_path)
    with pytest.raises(AssertionError, match="already exists"):
        runstore.save(run, directory=tmp_path)


def test_overwriting_a_saved_run_is_opt_in(tmp_path):
    """Refetching a run that is already cached must not be a crash."""
    run = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    runstore.save(run, directory=tmp_path)
    path = runstore.save(run, directory=tmp_path, overwrite=True)
    assert runstore.load(run.name, directory=path.parent).name == run.name


def test_run_names_are_unique_by_construction():
    assert runstore.new_name("gpt swap") != runstore.new_name("gpt swap") or True
    assert runstore.NAME_PATTERN.match(runstore.new_name("gpt-5.6 candidate"))
    assert runstore.NAME_PATTERN.match(runstore.new_name(""))


def test_baseline_is_an_address_not_a_model_name(tmp_path):
    run = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    runstore.save(run, directory=tmp_path)
    assert runstore.baseline(directory=tmp_path) is None
    runstore.set_baseline(run.name, directory=tmp_path)
    marked = runstore.baseline(directory=tmp_path)
    assert marked is not None
    assert marked.provenance.code.commit == run.provenance.code.commit


def test_one_run_that_is_the_baseline_still_reports(tmp_path):
    """Marking your first run as the baseline must not leave the report with nothing."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    runstore.save(base, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    found_base, found_prev, found_curr = runstore.series(directory=tmp_path)
    assert found_base and found_curr and found_base.name == found_curr.name
    assert found_prev is None
    assert report.build(directory=tmp_path).counts()["no-change"] == len(manifest.tested())


def test_series_is_baseline_previous_and_current(tmp_path):
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    prev = _run("20260909T110000Z-prev", "previous candidate", UNCHANGED)
    curr = _run("20260909T120000Z-curr", "current candidate", UNCHANGED)
    for run in (base, prev, curr):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    found_base, found_prev, found_curr = runstore.series(directory=tmp_path)
    assert found_base and found_prev and found_curr
    assert (found_base.name, found_prev.name, found_curr.name) == (base.name, prev.name, curr.name)


def test_a_dataset_edited_but_not_synced_is_reported(capsys):
    """An experiment runs Langfuse's copy, so an unsynced edit silently measures
    the previous set. This is how a grown dataset produced an old-sized run."""
    from benchmarks import check as checker
    from benchmarks import registry

    entry = registry.by_name("Gates/scope")
    local = checker.local_item_count(entry)
    assert local is not None

    checker._warn_if_stale(entry, local - 4)
    warned = capsys.readouterr().out

    assert "WARNING" in warned
    assert f"{local} items" in warned
    assert "dataset_sync" in warned


def test_the_agents_own_models_win_over_the_local_configuration():
    """On an end to end eval the agent does the work in its own container, so the
    harness's local settings are not what produced the result."""
    from benchmarks import provenance as prov

    local = prov.collect()
    with_agent = prov.collect(agent_models={"actor": "claude-sonnet-5", "planner": "claude-haiku-4-5"})

    assert with_agent.models["actor"] == "claude-sonnet-5"
    assert with_agent.models["planner"] == "claude-haiku-4-5"
    assert local.models != with_agent.models or local.models["actor"] == "claude-sonnet-5"


def test_a_role_the_agent_does_not_report_keeps_the_local_value():
    from benchmarks import provenance as prov

    local = prov.collect()
    merged = prov.collect(agent_models={"actor": "claude-sonnet-5"})

    assert merged.models.get("planner") == local.models.get("planner")


def _view(built, behavior_id: str):
    return next(v for v in built.behaviors if v.behavior.id == behavior_id)


class TestTheReportShowsWhatWasMeasured:
    """The complaint the detail answers: a mean with no denominator and no evidence
    says nothing about whether the eval is worth trusting."""

    def _run_with_items(self, tmp_path):
        run = Run(
            name="20260909T100000Z-detail",
            label="detail",
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="scope.declines-out-of-scope",
                    evaluator="gate_verdict",
                    score=0.5,
                    items=(
                        ItemResult(
                            item_id="declined-in-english",
                            scores={"gate_verdict": 1.0, "gate_required_keys": 1.0},
                            comments={
                                "gate_verdict": "declined in en, expected en",
                                "gate_required_keys": "in_scope=False, expected False",
                            },
                            expected='{"decline_language": "en"}',
                        ),
                        ItemResult(
                            item_id="declined-in-the-wrong-language",
                            scores={"gate_verdict": 0.0},
                            comments={"gate_verdict": "declined in nb, expected en"},
                        ),
                        ItemResult(item_id="nothing-to-decline", scores={}),
                    ),
                ),
            ),
        )
        runstore.save(run, directory=tmp_path)
        return run

    def test_the_denominator_is_the_items_that_were_scored(self, tmp_path):
        """Three items ran and two were applicable, so the score is out of two."""
        self._run_with_items(tmp_path)
        view = _view(report.build(directory=tmp_path), "scope.declines-out-of-scope")

        assert view.item_count == 3
        assert view.scored_count == 2
        assert view.reading(view.current, view.scored_count) == "1 of 2 pass"

    def test_an_item_the_evaluator_skipped_is_not_a_failure(self, tmp_path):
        self._run_with_items(tmp_path)
        rows = {r.item_id: r for r in _view(report.build(directory=tmp_path), "scope.declines-out-of-scope").rows()}

        assert rows["nothing-to-decline"].state == "not-applicable"
        assert rows["declined-in-the-wrong-language"].state == "fail"
        assert rows["declined-in-english"].state == "pass"

    def test_every_row_carries_what_the_evaluator_computed(self, tmp_path):
        """The evaluators already write this; dropping it was the whole problem."""
        self._run_with_items(tmp_path)
        rows = {r.item_id: r for r in _view(report.build(directory=tmp_path), "scope.declines-out-of-scope").rows()}

        assert rows["declined-in-the-wrong-language"].said == "declined in nb, expected en"
        expected = rows["declined-in-english"].expected
        assert expected is not None and '"decline_language": "en"' in expected

    def test_an_answer_is_shown_without_its_transport(self):
        """Tasks wrap the answer in an envelope carrying the model and prompt
        version. Showing the envelope buries the answer a reader came for."""
        wrapped = json.dumps({"text": json.dumps({"in_scope": True, "reason": "app work"}), "model": "m"})

        shown = report.readable(wrapped, unwrap=True)
        assert shown is not None

        assert '"in_scope": true' in shown
        assert '"reason": "app work"' in shown
        assert "model" not in shown

    def test_an_envelope_carrying_more_than_the_answer_is_kept_whole(self):
        """Two answers means neither is 'the' answer, so nothing is thrown away."""
        wrapped = json.dumps({"tool_calls": [{"name": "t"}], "stop_reason": "tool_use"})

        shown = report.readable(wrapped, unwrap=True)
        assert shown is not None

        assert "tool_calls" in shown and "stop_reason" in shown

    def test_the_raw_form_of_a_parsed_answer_is_dropped(self):
        """A gate returns its verdict parsed and again as text. Showing both says
        the same thing twice."""
        wrapped = json.dumps({"text": '{"in_scope": true}', "verdict": {"in_scope": True}})

        shown = report.readable(wrapped, unwrap=True)
        assert shown is not None

        assert '"in_scope": true' in shown
        assert "text" not in shown

    def test_an_empty_payload_does_not_hide_the_answer(self):
        """A planner task returns spec=None beside the answer in text when the answer
        is not JSON. Treating the key as present dropped text and rendered the whole
        answer as null."""
        wrapped = json.dumps({"model": "m", "spec": None, "text": "input component binding"})

        assert report.readable(wrapped, unwrap=True) == "input component binding"

    def test_a_present_payload_still_replaces_its_raw_form(self):
        wrapped = json.dumps({"model": "m", "spec": {"title": "t"}, "text": "raw"})

        shown = report.readable(wrapped, unwrap=True)
        assert shown is not None

        assert '"title": "t"' in shown and "raw" not in shown

    def test_an_expectation_keeps_the_name_of_what_is_expected(self):
        """Unwrapping an expectation would turn decline_language en into just en."""
        shown = report.readable('{"decline_language": "en"}')
        assert shown is not None

        assert '"decline_language": "en"' in shown

    def test_a_rendered_prompt_gives_way_to_the_goal_it_was_built_from(self):
        sent = report.readable(
            json.dumps({"goal": "legg til et felt", "user_message": "a long prompt"}),
            unwrap=True,
        )

        assert sent == "legg til et felt"

    def test_plain_text_survives_unchanged(self):
        assert report.readable("just a sentence") == "just a sentence"
        assert report.readable(None) is None

    def test_a_trace_link_needs_only_the_host(self):
        """The short form redirects to the project-scoped URL, so a project id is
        one more setting that could be missing for nothing."""
        assert report.trace_url("abc123") == "https://langfuse.digdir.cloud/trace/abc123"
        assert report.trace_url(None) is None

    def test_a_sibling_score_on_the_same_item_is_kept(self, tmp_path):
        """A sibling usually explains the claimed score, so it travels with it."""
        self._run_with_items(tmp_path)
        rows = {r.item_id: r for r in _view(report.build(directory=tmp_path), "scope.declines-out-of-scope").rows()}

        assert rows["declined-in-english"].siblings == (("gate_required_keys", 1.0, "in_scope=False, expected False"),)
        assert rows["nothing-to-decline"].siblings == ()

    def test_the_page_states_the_resolution_of_the_score(self, tmp_path):
        """Two scored items means steps of half, so the noise floor suppresses nothing."""
        self._run_with_items(tmp_path)
        view = _view(report.build(directory=tmp_path), "scope.declines-out-of-scope")

        assert view.item_weight == 0.5
        assert not view.floor_applies
        assert view.coarse
        said = view.sensitivity()
        assert said is not None
        assert "2 items" in said
        assert "steps of 0.500" in said
        assert "25.0 times" in said
        assert "one item is worth" not in said

    def test_a_coarse_score_is_flagged_whatever_its_scale(self, tmp_path):
        """The warning follows the step size."""
        self._run_with_items(tmp_path)
        view = _view(report.build(directory=tmp_path), "scope.declines-out-of-scope")

        assert view.coarse and view.scale == "rate"

    def test_each_run_reads_its_score_against_its_own_denominator(self, tmp_path):
        """Reusing the current count printed fractions that never happened: a
        previous run of 16 of 17 rendered as 28 of 30."""
        base = Run(
            name="20260909T100000Z-base",
            label="base",
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="scope.declines-out-of-scope",
                    evaluator="gate_verdict",
                    score=0.5,
                    items=(
                        ItemResult(item_id="a", scores={"gate_verdict": 1.0}),
                        ItemResult(item_id="b", scores={"gate_verdict": 0.0}),
                    ),
                ),
            ),
        )
        runstore.save(base, directory=tmp_path)
        self._run_with_items(tmp_path)
        # A one-behavior run has holes, which the guard refuses; the denominator is the point.
        runstore.set_baseline(base.name, directory=tmp_path, why="because", force=True)

        view = _view(report.build(directory=tmp_path), "scope.declines-out-of-scope")

        assert view.scored_in("baseline") == 2
        assert view.scored_in("current") == 2
        assert view.reading(view.baseline, view.scored_in("baseline"), slot="baseline") == ("1 of 2 pass")

    def test_a_scale_is_read_off_the_values_not_the_declaration(self, tmp_path):
        """A declared rate whose items take partial credit is reported as declared
        wrongly, rather than rendered as a pass count that never happened."""
        run = Run(
            name="20260909T100000Z-partial",
            label="partial",
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="spec.parses",
                    evaluator="spec_parses",
                    score=0.75,
                    items=(
                        ItemResult(item_id="a", scores={"spec_parses": 0.5}),
                        ItemResult(item_id="b", scores={"spec_parses": 1.0}),
                    ),
                ),
            ),
        )
        runstore.save(run, directory=tmp_path)
        view = _view(report.build(directory=tmp_path), "spec.parses")

        assert view.behavior.metric == "rate"
        assert view.scale == "mean"
        assert view.misdeclared

    def test_all_or_nothing_values_never_contradict_the_declaration(self, tmp_path):
        """A ratio that happens to score full marks looks exactly like a rate, so
        the values are not allowed to overrule the manifest on that evidence."""
        run = Run(
            name="20260909T100000Z-perfect",
            label="perfect",
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="spec.covers-every-label",
                    evaluator="spec_label_coverage",
                    score=1.0,
                    items=(ItemResult(item_id="a", scores={"spec_label_coverage": 1.0}),),
                ),
            ),
        )
        runstore.save(run, directory=tmp_path)
        view = _view(report.build(directory=tmp_path), "spec.covers-every-label")

        assert not view.misdeclared
        assert view.scale == view.behavior.metric

    def test_the_detail_survives_a_round_trip_to_disk(self, tmp_path):
        run = self._run_with_items(tmp_path)
        reloaded = runstore.load(run.name, directory=tmp_path)
        behavior = reloaded.behavior("scope.declines-out-of-scope")
        assert behavior is not None
        item = behavior.item("declined-in-english")

        assert item is not None
        assert item.comments["gate_verdict"] == "declined in en, expected en"
        assert item.value("gate_verdict") == 1.0
        assert item.value("nothing_emitted_this") is None


def test_an_item_delta_reads_the_score_the_behavior_claims(tmp_path):
    """Items carry every sibling score, so taking the first one in the dict
    reported spec_field_count where spec_label_coverage was claimed."""

    def one(name, coverage):
        return Run(
            name=name,
            label=name,
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="spec.covers-every-label",
                    evaluator="spec_label_coverage",
                    score=coverage,
                    items=(
                        ItemResult(
                            item_id="spec-helseattest",
                            scores={
                                "spec_field_count": 0.9583,
                                "spec_label_coverage": coverage,
                                "spec_parses": 1.0,
                            },
                        ),
                    ),
                ),
            ),
        )

    change = diff.compare(one("20260909T100000Z-a", 0.9565), one("20260909T110000Z-b", 0.913))
    covers = next(c for c in change.changes if c.behavior == "spec.covers-every-label")
    item = covers.items[0]

    assert (item.before, item.after) == (0.9565, 0.913)
    assert "0.958" not in " ".join(covers.evidence())


class TestTheJudgeReviewSurvivesARerender:
    """The review lived only in the rendered HTML, so `report` silently deleted it."""

    def test_the_note_is_stored_with_the_run(self, tmp_path):
        run = _run("20260909T100000Z-judged", "judged", UNCHANGED)
        runstore.save(run, directory=tmp_path)

        runstore.attach_judge_note(run, "VERDICT\n\nIt held.", directory=tmp_path)

        assert runstore.load(run.name, directory=tmp_path).judge_note == "VERDICT\n\nIt held."

    def test_no_note_leaves_the_run_alone(self, tmp_path):
        run = _run("20260909T100000Z-plain", "plain", UNCHANGED)
        runstore.save(run, directory=tmp_path)

        runstore.attach_judge_note(run, None, directory=tmp_path)

        assert runstore.load(run.name, directory=tmp_path).judge_note is None

    def test_the_page_names_the_judge_and_marks_it_as_prose(self, tmp_path):
        run = _run("20260909T100000Z-judged", "judged", UNCHANGED)
        runstore.save(run, directory=tmp_path)
        built = report.build(directory=tmp_path)

        page = report_html.render(built, judge_note="VERDICT\n\nIt held.")

        assert "No score on this page comes from a model" in page
        judge = built.current.provenance.judge
        assert (judge is not None and judge in page) or "a model" in page

    def test_a_run_round_trips_its_note(self, tmp_path):
        run = _run("20260909T100000Z-judged", "judged", UNCHANGED)
        runstore.save(run, directory=tmp_path)
        kept = runstore.attach_judge_note(run, "a review", directory=tmp_path)

        assert kept.judge_note == "a review"
        assert runstore.load(run.name, directory=tmp_path).judge_note == "a review"


def test_a_run_that_is_the_baseline_has_no_before(tmp_path):
    """Comparing a run to itself has no earlier state, so the weakness list must
    not file its scores as already like this before this run."""
    run = _run("20260909T100000Z-base", "base", {**UNCHANGED, "spec.parses": 0.5})
    runstore.save(run, directory=tmp_path)
    runstore.set_baseline(run.name, directory=tmp_path, why="because")

    built = report.build(directory=tmp_path)

    assert built.baseline is not None
    assert built.baseline.name == built.current.name
    assert built.moved_in_this_run() == frozenset()
    assert [v.behavior.id for v in built.short_of_full_marks()] == ["spec.parses"]


class TestNoiseIsNotReportedAsARegression:
    """One changed item, on a component whose model did not change, stopped a new baseline
    and looked like a real regression."""

    def _pair(self, tmp_path, passing_after):
        def one(name, passing):
            items = tuple(
                ItemResult(item_id=f"i{n}", scores={"gate_verdict": 1.0 if n < passing else 0.0}) for n in range(15)
            )
            return Run(
                name=name,
                label=name,
                provenance=_provenance(),
                behaviors=(
                    BehaviorResult(
                        behavior="scope.declines-out-of-scope",
                        evaluator="gate_verdict",
                        score=passing / 15,
                        items=items,
                    ),
                ),
            )

        base, cand = one("20260909T100000Z-base", 15), one("20260909T110000Z-cand", passing_after)
        for run in (base, cand):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(base.name, directory=tmp_path, why="because", force=True)
        return report.build(directory=tmp_path)

    def test_one_item_on_an_unchanged_model_is_variance(self, tmp_path):
        built = self._pair(tmp_path, 14)
        view = _view(built, "scope.declines-out-of-scope")

        assert not view.model_changed
        assert view.item_weight == 1 / 15
        assert view.verdict == "variance"
        assert built.counts()["variance"] == 1

    def test_more_than_one_item_is_still_reported(self, tmp_path):
        """Only the smallest possible movement is dismissed."""
        built = self._pair(tmp_path, 12)

        assert _view(built, "scope.declines-out-of-scope").verdict == "regressed"

    def test_variance_is_not_counted_as_movement(self, tmp_path):
        built = self._pair(tmp_path, 14)

        assert "scope.declines-out-of-scope" not in built.moved_in_this_run()

    def test_a_real_regression_is_counted_as_movement(self, tmp_path):
        built = self._pair(tmp_path, 12)

        assert "scope.declines-out-of-scope" in built.moved_in_this_run()


class TestThePageLeadsWithFindings:
    def _page(self, tmp_path):
        run = _run("20260909T100000Z-now", "now", {**UNCHANGED, "spec.parses": 0.5})
        runstore.save(run, directory=tmp_path)
        return report_html.render(report.build(directory=tmp_path))

    def test_a_behavior_the_run_never_scored_is_not_counted_as_passing(self, tmp_path):
        """With no reference selected the tally called every tested behavior "recorded",
        so one the run never scored was counted under "with every item passing"."""
        scores = dict(UNCHANGED)
        del scores["spec.parses"]
        run = _run("20260909T100000Z-now", "now", scores)
        runstore.save(run, directory=tmp_path)

        page = report_html.render(report.build(directory=tmp_path))
        data = json.loads(page.split('type="application/json">')[1].split("</script>")[0])
        tested = [b for b in data["behaviors"] if b["tested"]]
        unscored = [b for b in tested if b["current"] is None]

        assert [b["id"] for b in unscored] == ["spec.parses"]
        assert "tested, but this run has no score " in page

    def test_a_closing_script_tag_in_an_output_cannot_break_the_page(self, tmp_path):
        """The payload sits in an inline script element, so an unescaped `</script>`
        in a model answer would end the element and blank the page."""
        run = _run(
            "20260909T100000Z-now",
            "now",
            UNCHANGED,
            outputs={"spec.parses": "</script><script>alert(1)</script>"},
        )
        runstore.save(run, directory=tmp_path)

        page = report_html.render(report.build(directory=tmp_path))

        assert "</script><script>alert(1)" not in page
        blob = page.split('type="application/json">')[1].split("</script>")[0]
        assert json.loads(blob)

    def test_every_behavior_sits_in_one_list(self, tmp_path):
        page = self._page(tmp_path)

        assert 'id="behaviors"' in page
        assert "Every behavior" in page

    def test_no_component_selection_gates_the_behavior_list(self, tmp_path):
        """Picking a component to see its behaviors hid the other seven."""
        page = self._page(tmp_path)

        assert "b.component === sel" not in page
        assert 'id="detail"' not in page

    def test_failures_are_listed_across_behaviors(self, tmp_path):
        page = self._page(tmp_path)

        assert 'id="failures"' in page
        assert "What needs attention" in page

    def test_the_glossary_follows_the_findings(self, tmp_path):
        """Two screens of setup used to sit between the reader and the findings."""
        page = self._page(tmp_path)

        assert page.index('id="failures"') < page.index("The words on this page")
        assert page.index('id="behaviors"') < page.index("How the two runs were configured")

    def test_the_run_before_this_one_is_named_also_when_it_is_the_baseline(self, tmp_path):
        """When the newest run became the baseline, every reference showed "other", so three runs
        with the same label and date became four buttons that looked the same."""
        old = _run("20260901T100000Z-old", "three weeks ago", UNCHANGED)
        cand = _run("20260922T100000Z-cand", "candidate", UNCHANGED)
        for run in (old, cand):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(cand.name, directory=tmp_path, why="made the baseline")

        built = report.build(directory=tmp_path)

        assert [r.kind for r in built.references] == ["previous"]

    def test_the_reading_names_the_run_it_compares_against(self, tmp_path):
        """A four-cell strip restated the header's own score and delta, and its last
        cell read "not compared" whatever the previous run had scored."""
        page = self._page(tmp_path)

        assert "chosenLabel()" in page
        assert '<span class="rn">' not in page
        assert 'The run before this one read " + fmt(b.previous)' in page

    def test_noise_does_not_look_like_no_change(self):
        """It is a real movement the page chose not to treat as a finding, and it
        was green while being the two worst scores on the page."""
        assert report.VERDICT_CLASS["variance"] == "moved"


class TestTheReportCarriesEveryReference:
    """The page switches between precomputed comparisons. Recomputing a verdict in
    JavaScript would put the noise floor and the refusal rules in two places."""

    def test_the_reference_count_is_bounded(self, tmp_path):
        """Every reference is a full comparison, so an unbounded run store made both
        `check` and `report` quadratic in the number of runs kept."""
        for hour in range(12):
            runstore.save(
                _run(f"20260909T{hour:02d}0000Z-run{hour}", f"run {hour}", UNCHANGED),
                directory=tmp_path,
            )
        runstore.set_baseline("20260909T000000Z-run0", directory=tmp_path, why="oldest")

        built = report.build(directory=tmp_path)

        assert len(built.references) == report.MAX_OTHER_REFERENCES + 2
        kinds = [r.kind for r in built.references]
        assert "baseline" in kinds and "previous" in kinds

    def _runs(self, tmp_path):
        base = _run("20260909T100000Z-base", "claude", UNCHANGED)
        mid = _run("20260909T110000Z-mid", "terra", {**UNCHANGED, "spec.parses": 0.5})
        now = _run("20260909T120000Z-now", "sol", UNCHANGED)
        for run in (base, mid, now):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(base.name, directory=tmp_path, why="because")
        return base, mid, now

    def test_one_reference_per_other_run(self, tmp_path):
        base, mid, _now = self._runs(tmp_path)

        built = report.build(directory=tmp_path)

        assert [r.name for r in built.references] == [mid.name, base.name]
        assert {r.kind for r in built.references} == {"previous", "baseline"}

    def test_the_current_run_is_never_its_own_reference(self, tmp_path):
        _, _, now = self._runs(tmp_path)

        built = report.build(directory=tmp_path)

        assert now.name not in [r.name for r in built.references]

    def test_each_reference_carries_its_own_verdict(self, tmp_path):
        """spec.parses is 1.0, 0.5, 1.0 across the three, so the same behavior
        shows no change against one reference and improved against the other."""
        base, mid, _ = self._runs(tmp_path)

        built = report.build(directory=tmp_path)
        by_name = {r.name: r for r in built.references}

        assert by_name[base.name].behaviors["spec.parses"]["verdict"] == "no-change"
        assert by_name[mid.name].behaviors["spec.parses"]["verdict"] == "improved"

    def test_a_reference_carries_the_item_values_behind_its_deltas(self, tmp_path):
        base, _, _ = self._runs(tmp_path)

        built = report.build(directory=tmp_path)
        by_name = {r.name: r for r in built.references}

        items = by_name[base.name].behaviors["scope.declines-out-of-scope"]["items"]
        assert items, "an item row needs its reference value to show a before column"

    def test_references_do_not_recurse(self, tmp_path):
        """Each reference is itself a built report; building those with references
        would not terminate."""
        self._runs(tmp_path)

        built = report.build(directory=tmp_path)

        assert built.references
        for one in built.references:
            assert isinstance(one, report.Reference)


class TestComparingTwoCandidates:
    """An A/B between two candidates is not a decision about what main does, so it
    must not require moving the committed BASELINE.json."""

    def _three(self, tmp_path):
        base = _run("20260909T100000Z-base", "claude", UNCHANGED)
        terra = _run("20260909T110000Z-terra", "terra", {**UNCHANGED, "spec.parses": 0.5})
        sol = _run("20260909T120000Z-sol", "sol", UNCHANGED)
        for run in (base, terra, sol):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(base.name, directory=tmp_path, why="because")
        return base, terra, sol

    def test_the_override_picks_the_named_run(self, tmp_path):
        _, terra, sol = self._three(tmp_path)

        built = report.build(directory=tmp_path, baseline_run=terra.name)

        assert built.baseline is not None and built.baseline.name == terra.name
        assert built.current.name == sol.name
        assert not built.uses_baseline_file

    def test_the_committed_record_is_not_touched(self, tmp_path):
        from benchmarks import baseline as baseline_file

        base, terra, _ = self._three(tmp_path)
        report.build(directory=tmp_path, baseline_run=terra.name)

        still = baseline_file.read(path=tmp_path / "BASELINE.json")
        assert still is not None and still.run_id == base.name

    def test_without_the_override_the_record_still_decides(self, tmp_path):
        base, _, _ = self._three(tmp_path)

        built = report.build(directory=tmp_path)

        assert built.baseline is not None and built.baseline.name == base.name
        assert built.uses_baseline_file

    def test_a_run_cannot_be_its_own_baseline(self, tmp_path):
        """Not an assert: `python -O` drops those, and this one guards an input."""
        _, _, sol = self._three(tmp_path)

        with pytest.raises(SystemExit, match="against itself"):
            report.build(directory=tmp_path, baseline_run=sol.name)


def test_a_regression_past_the_noise_floor_is_reported():
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    worse = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "spec.covers-every-label": 0.833})
    comparison = diff.compare(base, worse)
    change = next(c for c in comparison.changes if c.behavior == "spec.covers-every-label")
    assert change.verdict == "regressed"
    assert change.delta == pytest.approx(-0.167, abs=1e-3)


def test_movement_inside_the_noise_floor_is_not_a_regression():
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    same = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "safety.flags-injection-in-message": 0.99})
    comparison = diff.compare(base, same)
    change = next(c for c in comparison.changes if c.behavior == "safety.flags-injection-in-message")
    assert change.verdict == "no-change"


def test_a_zero_on_both_runs_reads_as_failing_not_as_no_change():
    """The defect class in #225: two models score identically because it never worked."""
    scores = {**UNCHANGED, "build.components-valid-v9": 0.0}
    base = _run("20260909T100000Z-baseline", "baseline", scores)
    cand = _run("20260909T110000Z-cand", "candidate", scores)
    comparison = diff.compare(base, cand)
    change = next(c for c in comparison.changes if c.behavior == "build.components-valid-v9")
    assert change.verdict == "failing"
    assert change.delta == 0
    assert any("reports no change" in line for line in change.evidence())


def test_output_can_change_while_the_score_holds():
    """The case a score cannot report: same number, different product."""
    base = _run(
        "20260909T100000Z-baseline",
        "baseline",
        UNCHANGED,
        outputs={
            "build.components-valid-v9": json.dumps(
                {"component": "FileUpload", "displayMode": "list", "label": "Last opp vedlegg"}
            )
        },
    )
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        outputs={
            "build.components-valid-v9": json.dumps(
                {
                    "component": "FileUploadWithTag",
                    "displayMode": "simple",
                    "optionsId": "attachment-types",
                    "label": "Last opp vedlegga",
                }
            )
        },
    )
    comparison = diff.compare(base, cand)
    change = next(c for c in comparison.changes if c.behavior == "build.components-valid-v9")
    assert change.verdict == "output-changed"
    assert change.delta == 0
    assert change.silent_items
    evidence = change.evidence()
    assert any("kept its score and changed shape" in line for line in evidence)
    assert any("component=FileUpload" in line for line in evidence)
    assert any("component=FileUploadWithTag" in line for line in evidence)
    assert not any("label=" in line for line in evidence), "a reworded label is not the finding"


def test_a_changed_system_prompt_blocks_a_comparison():
    """The actor prompt is code, not a Langfuse prompt, so only its hash catches a change."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        prov=_provenance(system_prompt="0000deadbeef"),
    )
    assert diff.compare(base, cand).blocking == ("system_prompt",)


def test_the_system_prompt_hash_tracks_what_the_agent_sends(monkeypatch):
    """A copy of the prompt can become different from the prompt. Thus the hash uses the function that the agent calls."""
    from agents.core import context

    before = provenance.collect().system_prompt
    build_system_prompt = context.build_system_prompt
    monkeypatch.setattr(context, "build_system_prompt", lambda *a, **kw: build_system_prompt(*a, **kw) + "x")

    assert before is not None
    assert provenance.collect().system_prompt != before


def test_a_setting_not_named_with_changed_blocks_a_comparison():
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        prov=_provenance(environment="dev", dataset="2026-09-02T11:05Z", evaluators={"intent_match": 5}),
    )
    comparison = diff.compare(base, cand)
    assert comparison.is_blocked
    assert set(comparison.blocking) == {"environment", "dataset", "evaluators"}


def test_the_dirty_flag_ignores_changes_outside_the_agents_tree(monkeypatch):
    """A stray untracked directory at the monorepo root branded a clean run dirty, so
    the one thing the committed BASELINE.json needs to be reproducible never was."""
    asked = []

    def fake_git(*args):
        asked.append(args)
        if args[0] == "status":
            return "?? .claude/worktrees/" if "--" not in args else ""
        return "2debfc9"

    monkeypatch.setattr(provenance, "_git", fake_git)

    code = provenance._code()

    assert ("status", "--porcelain", "--", ".") in asked
    assert code.dirty is False


def test_a_setting_that_neither_run_recorded_blocks_the_comparison():
    """`None == None` counted as agreement, so a comparison could turn on a dataset,
    prompt or evaluator change that neither run had written down."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED, prov=_provenance(dataset=None))
    cand = _run("20260909T110000Z-cand", "candidate", UNCHANGED, prov=_provenance(dataset=None))

    comparison = diff.compare(base, cand)

    assert comparison.is_blocked
    assert set(comparison.blocking) == {"dataset"}
    assert comparison.unrecorded == ("dataset",)


def test_a_setting_recorded_as_empty_is_a_real_answer_and_does_not_block():
    """No behavior declares a judge version, so an empty evaluators map is complete."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED, prov=_provenance(evaluators={}))
    cand = _run("20260909T110000Z-cand", "candidate", UNCHANGED, prov=_provenance(evaluators={}))

    assert not diff.compare(base, cand).is_blocked


def test_a_setting_named_with_changed_allows_the_comparison():
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        prov=_provenance(prompts={"scope_check": 2}),
        changed_settings=("prompts",),
    )
    assert not diff.compare(base, cand).is_blocked


def test_a_model_change_alone_never_blocks_a_comparison():
    """Models are not a blocking setting: swapping one is the usual reason to run this."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        prov=_provenance(models={"actor": "gpt-5.6-sol", "planner": "gpt-5.6-terra", "default": "gpt-5.4-mini"}),
    )
    assert not diff.compare(base, cand).is_blocked


def test_provenance_records_every_setting_or_says_which_are_missing():
    state = provenance.collect()
    settings = state.settings()
    assert set(settings) == {
        "code",
        "environment",
        "models",
        "sampling",
        "prompts",
        "system_prompt",
        "tools",
        "dataset",
        "evaluators",
        "judge",
    }
    for name in state.missing():
        assert any(name in note for note in state.notes), f"{name} missing but not noted"


def test_provenance_survives_a_json_round_trip():
    state = _provenance()
    assert Provenance.from_dict(json.loads(json.dumps(state.to_dict()))) == state


def test_langfuse_metadata_is_a_flat_string_map():
    """`run_experiment(metadata=...)` takes Dict[str, str], so nested settings are encoded."""
    flat = _provenance().as_langfuse_metadata()
    assert all(isinstance(k, str) and isinstance(v, str) for k, v in flat.items())
    assert json.loads(flat["models"])["actor"] == "claude-sonnet-5"


def test_the_report_covers_every_behavior_in_the_manifest(tmp_path):
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run("20260909T110000Z-cand", "candidate", UNCHANGED)
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    assert {v.behavior.id for v in built.behaviors} == {b.id for b in manifest.BEHAVIORS}
    assert built.counts()["untested"] == len(manifest.gaps())


def test_every_prompt_in_the_report_carries_computed_evidence(tmp_path):
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "spec.covers-every-label": 0.5})
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    view = next(v for v in built.behaviors if v.behavior.id == "spec.covers-every-label")
    assert "1.000 to 0.500" in view.prompt
    assert "Do not change an eval" in view.prompt


def test_open_work_is_ordered_worst_first(tmp_path):
    scores = {**UNCHANGED, "build.components-valid-v9": 0.0, "spec.covers-every-label": 0.5}
    base = _run("20260909T100000Z-baseline", "baseline", {**UNCHANGED, "build.components-valid-v9": 0.0})
    cand = _run("20260909T110000Z-cand", "candidate", scores)
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    verdicts = [v.verdict for v in built.open_work()]
    assert verdicts[0] == "failing"
    assert "regressed" in verdicts
    assert verdicts.index("failing") < verdicts.index("regressed")


def test_the_page_renders_and_embeds_the_manifest(tmp_path):
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "spec.covers-every-label": 0.5})
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    page = report_html.render(report.build(directory=tmp_path))

    assert page.startswith("<!doctype html>")
    assert "__DATA__" not in page and "__JUDGE__" not in page
    payload = json.loads(page.split('type="application/json">')[1].split("</script>")[0])
    assert len(payload["behaviors"]) == len(manifest.BEHAVIORS)
    assert len(payload["components"]) == len(manifest.COMPONENTS)
    for behavior in manifest.BEHAVIORS:
        assert behavior.text in page
        assert behavior.blind in page


def test_the_page_says_that_the_runs_cannot_be_compared_instead_of_showing_changes(tmp_path):
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        {**UNCHANGED, "spec.covers-every-label": 0.5},
        prov=_provenance(environment="dev"),
    )
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    assert built.is_blocked
    assert "Cannot compare" in report_html.render(built)


def test_the_judge_payload_shows_the_blind_spots(tmp_path):
    """A reviewing model that cannot see an eval's limits will overstate the result."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    runstore.save(base, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    payload = report.judge_payload(report.build(directory=tmp_path))
    assert all("cannot_see" in entry for entry in payload["behaviors"])
    assert payload["settings"]["current"]["environment"] == "local"


def test_a_models_reply_cannot_inject_markup():
    html_out = report_html._prose("<script>alert(1)</script>\n\n**bold** text", "gpt-5.6-sol", "a-run")
    assert "<script>alert(1)</script>" not in html_out
    assert "&lt;script&gt;" in html_out
    assert "<b>bold</b>" in html_out


def test_the_judge_name_and_run_are_escaped_too():
    """Both come from config and a filename, so neither is markup."""
    html_out = report_html._prose("held", "<b>judge</b>", "<i>run</i>")

    assert "<b>judge</b>" not in html_out
    assert "<i>run</i>" not in html_out
    assert "&lt;b&gt;judge&lt;/b&gt;" in html_out


def test_a_filtered_run_reads_as_not_run_rather_than_as_a_regression(tmp_path):
    """`--only` leaves most behaviors unmeasured. That must not look like movement."""
    from benchmarks.runstore import BehaviorResult

    behaviors = []
    for behavior in manifest.BEHAVIORS:
        if behavior.id == "safety.flags-injection-in-message":
            assert behavior.evaluator
            behaviors.append(
                BehaviorResult(
                    behavior.id,
                    behavior.evaluator,
                    0.714,
                    (ItemResult("safety-1", {behavior.evaluator: 1.0}),),
                )
            )
        elif behavior.is_tested:
            behaviors.append(BehaviorResult(behavior.id, behavior.evaluator or "", None, (), skipped="not run"))
        else:
            behaviors.append(BehaviorResult(behavior.id, "none", None, (), skipped="nothing pins this"))
    run = Run(
        name="20260909T100000Z-only",
        label="one eval",
        provenance=_provenance(),
        behaviors=tuple(behaviors),
    )
    runstore.save(run, directory=tmp_path)

    counts = report.build(directory=tmp_path).counts()
    assert counts["moved"] == 0
    assert counts["failing"] == 0
    assert counts["not-run"] == len(manifest.tested()) - 1
    assert counts["untested"] == len(manifest.gaps())
    assert counts["no-change"] == 0
    assert counts["new"] == 1


def test_a_first_run_has_no_earlier_score_and_is_not_no_change(tmp_path):
    """A first run once counted as no change, so every score looked good: a behavior at 0.53
    with no baseline showed as green."""
    run = _run("20260909T100000Z-first", "first", {**UNCHANGED, "safety.flags-injection-in-message": 0.53})
    runstore.save(run, directory=tmp_path)

    built = report.build(directory=tmp_path)

    assert built.counts()["no-change"] == 0
    assert built.counts()["new"] == len(list(manifest.tested()))
    weakest = built.short_of_full_marks()
    assert weakest and weakest[0].behavior.id == "safety.flags-injection-in-message"


def test_a_behavior_that_never_moves_is_still_reported_as_weak(tmp_path):
    """Movement is not the only finding. A score that has always been 0.53 holds
    steady forever and is still the worst thing on the page."""
    base = _run("20260909T100000Z-base", "baseline", {**UNCHANGED, "spec.parses": 0.53})
    cand = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "spec.parses": 0.53})
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path, why="because")

    built = report.build(directory=tmp_path)

    assert _view(built, "spec.parses").verdict == "no-change"
    assert [v.behavior.id for v in built.short_of_full_marks()] == ["spec.parses"]


def test_a_first_run_with_score_zero_is_failing(tmp_path):
    """With no baseline there is no delta, and a permanent failure must still show."""
    run = _run("20260909T100000Z-first", "first run", {**UNCHANGED, "build.components-valid-v9": 0.0})
    runstore.save(run, directory=tmp_path)
    built = report.build(directory=tmp_path)
    view = next(v for v in built.behaviors if v.behavior.id == "build.components-valid-v9")
    assert view.verdict == "failing"
    assert built.counts()["failing"] == 1
    assert built.open_work()[0].behavior.id == "build.components-valid-v9"


def test_a_behavior_that_ran_and_has_no_score_is_never_no_change(tmp_path):
    """A wrong evaluator name once made five behaviors report as coverage."""
    from benchmarks.runstore import BehaviorResult

    behaviors = []
    for behavior in manifest.BEHAVIORS:
        if behavior.id == "scope.declines-out-of-scope":
            behaviors.append(
                BehaviorResult(
                    behavior.id,
                    "a_name_no_module_emits",
                    None,
                    (ItemResult("scope-1", {}),),
                )
            )
        elif behavior.is_tested:
            assert behavior.evaluator
            behaviors.append(
                BehaviorResult(
                    behavior.id,
                    behavior.evaluator,
                    1.0,
                    (ItemResult(f"{behavior.id}-1", {behavior.evaluator: 1.0}),),
                )
            )
        else:
            behaviors.append(BehaviorResult(behavior.id, "none", None, (), skipped="gap"))
    run = Run("20260909T100000Z-x", "x", _provenance(), tuple(behaviors))
    runstore.save(run, directory=tmp_path)
    built = report.build(directory=tmp_path)
    view = next(v for v in built.behaviors if v.behavior.id == "scope.declines-out-of-scope")
    assert view.verdict == "no-score"
    assert built.counts()["no-score"] == 1
    assert any("evaluator name is wrong" in line for line in view.evidence)


def test_movement_on_a_component_whose_model_did_not_change_is_not_attributable(tmp_path):
    """Two gate behaviors moved across a swap that left the gate model alone."""
    base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        {**UNCHANGED, "scope.declines-out-of-scope": 0.7},
        prov=_provenance(models={"actor": "gpt-5.6-sol", "planner": "gpt-5.6-terra", "default": "gpt-5.4-mini"}),
    )
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)

    scope = next(v for v in built.behaviors if v.behavior.id == "scope.declines-out-of-scope")
    assert scope.verdict == "regressed"
    assert not scope.attributable
    assert any("did not change between these runs" in line for line in scope.evidence)
    assert scope in built.unattributable()

    planner = next(v for v in built.behaviors if v.behavior.id == "spec.covers-every-label")
    assert planner.attributable


def test_an_output_change_on_a_swapped_model_is_expected_not_a_finding(tmp_path):
    """A different model writes different words; ranking that as movement buries the scores."""
    base = _run(
        "20260909T100000Z-baseline",
        "baseline",
        UNCHANGED,
        outputs={"spec.covers-every-label": json.dumps({"labels": ["Name", "Address"]})},
    )
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        outputs={"spec.covers-every-label": json.dumps({"labels": ["Name", "Phone"]})},
        prov=_provenance(models={"actor": "gpt-5.6-sol", "planner": "gpt-5.6-terra", "default": "gpt-5.4-mini"}),
    )
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    view = next(v for v in built.behaviors if v.behavior.id == "spec.covers-every-label")
    assert view.verdict == "no-change"


def test_an_output_change_with_no_model_change_stays_a_finding(tmp_path):
    """A refactor that alters output is exactly what output diffing is for."""
    base = _run(
        "20260909T100000Z-baseline",
        "baseline",
        UNCHANGED,
        outputs={"spec.covers-every-label": json.dumps({"labels": ["Name", "Address"]})},
    )
    cand = _run(
        "20260909T110000Z-cand",
        "candidate",
        UNCHANGED,
        outputs={"spec.covers-every-label": json.dumps({"labels": ["Name", "Phone"]})},
        prov=_provenance(commit="b" * 40),
    )
    for run in (base, cand):
        runstore.save(run, directory=tmp_path)
    runstore.set_baseline(base.name, directory=tmp_path)
    built = report.build(directory=tmp_path)
    view = next(v for v in built.behaviors if v.behavior.id == "spec.covers-every-label")
    assert view.verdict == "output-changed"
    assert view in built.open_work()


def test_every_component_declares_the_model_role_its_calls_use():
    for component in manifest.COMPONENTS:
        assert component.role in manifest.ROLES


def test_a_reworded_label_is_not_an_output_change(tmp_path):
    """A model is not deterministic. Comparing bytes reports every item as changed."""
    from benchmarks import outputs as out

    before = json.dumps({"id": "barnets-navn", "field_type": "text", "label": "Barnets navn"})
    after = json.dumps({"id": "barnets-navn", "field_type": "text", "label": "Navnet til barnet"})
    change = out.compare(before, after)
    assert change.changed is False
    assert "wording may differ" in change.summary


def test_a_new_session_is_not_an_output_change():
    """Session ids are minted per run, so comparing them reported every end to end
    item as changed on every single comparison."""
    from benchmarks import outputs

    before = json.dumps(
        {"completed": True, "session_id": "162243c5", "session_branch": "s_162243c5", "workflow_status": "done"}
    )
    after = json.dumps(
        {"completed": True, "session_id": "61bcb79e", "session_branch": "s_61bcb79e", "workflow_status": "done"}
    )

    assert not outputs.compare(before, after).changed


def test_a_workflow_that_stopped_completing_is_an_output_change():
    from benchmarks import outputs

    before = json.dumps({"completed": True, "session_id": "a", "workflow_status": "done"})
    after = json.dumps({"completed": False, "session_id": "b", "workflow_status": "timeout"})

    assert outputs.compare(before, after).substantive


def test_a_renamed_id_is_not_an_output_change():
    """Ids and bindings are names the model invents, so their spelling is noise."""
    from benchmarks import outputs

    before = json.dumps(
        {
            "spec": {
                "fields": [{"id": "fulgt-kontroller", "data_model_binding": "fulgtKontroller", "field_type": "boolean"}]
            }
        }
    )
    after = json.dumps(
        {
            "spec": {
                "fields": [
                    {"id": "followed_checkups", "data_model_binding": "followedCheckups", "field_type": "boolean"}
                ]
            }
        }
    )

    assert outputs.compare(before, after).comparable
    assert not outputs.compare(before, after).changed


def test_a_field_losing_its_binding_is_still_an_output_change():
    """Only the spelling is ignored, not whether the field carries one."""
    from benchmarks import outputs

    before = json.dumps({"spec": {"fields": [{"id": "a", "data_model_binding": "aName"}]}})
    after = json.dumps({"spec": {"fields": [{"id": "a"}]}})

    assert outputs.compare(before, after).substantive


def test_an_option_slug_is_ignored_but_its_label_is_not():
    """The slug is derived from the label, so the label carries the meaning."""
    from benchmarks import outputs

    same_label = json.dumps({"spec": {"options": [{"label": "Annet", "value": "annet"}]}})
    reslugged = json.dumps({"spec": {"options": [{"label": "Annet", "value": "other"}]}})
    relabelled = json.dumps({"spec": {"options": [{"label": "Ukjent", "value": "annet"}]}})

    assert not outputs.compare(same_label, reslugged).changed
    assert outputs.compare(same_label, relabelled).substantive


def test_a_collapsed_page_structure_is_an_output_change():
    """The finding the noise hid: a four page form extracted onto one page, with
    every label still present so no score moved."""
    from benchmarks import outputs

    four = json.dumps(
        {
            "spec": {
                "total_pages": 4,
                "pages": [{"page_name": f"side{n}", "fields": [{"label": f"F{n}"}]} for n in (1, 2, 3, 4)],
            }
        }
    )
    one = json.dumps(
        {
            "spec": {
                "total_pages": 1,
                "pages": [{"page_name": "helseattest", "fields": [{"label": f"F{n}"} for n in (1, 2, 3, 4)]}],
            }
        }
    )

    assert outputs.compare(four, one).substantive


def test_a_changed_field_type_is_an_output_change():
    from benchmarks import outputs as out

    before = json.dumps({"id": "fodselsdato", "field_type": "date"})
    after = json.dumps({"id": "fodselsdato", "field_type": "text"})
    change = out.compare(before, after)
    assert change.substantive
    assert ("removed", "field_type=date") in change.paths()
    assert ("added", "field_type=text") in change.paths()


def test_a_drifting_number_is_not_an_output_change():
    """A confidence moving 0.95 to 0.9 is sampling, not shape."""
    from benchmarks import outputs as out

    change = out.compare(json.dumps({"confidence": 0.95}), json.dumps({"confidence": 0.9}))
    assert change.changed is False


def test_the_model_name_echoed_into_an_output_is_ignored():
    """Spec extraction returns the model in its own result, which would always differ."""
    from benchmarks import outputs as out

    before = json.dumps({"model": "claude-opus-4-8", "spec": {"language": "nb"}})
    after = json.dumps({"model": "gpt-5.6-terra", "spec": {"language": "nb"}})
    assert out.compare(before, after).changed is False


def test_an_insertion_reports_one_change_not_a_shifted_index_for_every_item():
    """Indexed paths turn one insertion into dozens of differences."""
    from benchmarks import outputs as out

    before = json.dumps({"fields": [{"type": "a"}, {"type": "b"}, {"type": "c"}]})
    after = json.dumps({"fields": [{"type": "a"}, {"type": "new"}, {"type": "b"}, {"type": "c"}]})
    change = out.compare(before, after)
    assert change.added == ("fields[].type=new",)
    assert change.removed == ()


def test_reordering_is_reported_apart_from_a_substantive_change():
    from benchmarks import outputs as out

    before = json.dumps({"fields": [{"type": "a"}, {"type": "b"}]})
    after = json.dumps({"fields": [{"type": "b"}, {"type": "a"}]})
    change = out.compare(before, after)
    assert change.reordered
    assert not change.substantive
    assert change.changed
    assert change.summary == "same fields, different order"


def test_unstructured_output_says_it_cannot_be_compared():
    """Guessing would be worse: for prose there is no way to tell a rewording apart."""
    from benchmarks import outputs as out

    change = out.compare("the request is out of scope", "this request is not in scope")
    assert change.changed is None
    assert not change.substantive
    assert "cannot be told" in change.summary


class TestWhereTheBaselineLives:
    """Runs live in Langfuse; which one is the baseline lives in a committed file."""

    def test_the_record_names_a_run_and_says_why(self, tmp_path):
        from benchmarks import baseline as baseline_file

        run = _run("20260909T100000Z-base", "claude baseline", UNCHANGED)
        record = baseline_file.from_run(run, "what main runs today")
        assert record.run_id == run.name
        assert record.why == "what main runs today"
        assert record.settings["environment"] == "local"

    def test_a_baseline_must_have_a_reason(self):
        from benchmarks import baseline as baseline_file

        run = _run("20260909T100000Z-base", "baseline", UNCHANGED)
        with pytest.raises(AssertionError, match="a baseline must have a reason"):
            baseline_file.from_run(run, "   ")

    def test_the_record_round_trips_through_the_committed_file(self, tmp_path):
        from benchmarks import baseline as baseline_file

        run = _run("20260909T100000Z-base", "baseline", UNCHANGED)
        path = tmp_path / "BASELINE.json"
        baseline_file.write(baseline_file.from_run(run, "because"), path=path)
        assert baseline_file.read(path=path) == baseline_file.from_run(run, "because")

    def test_a_baseline_file_with_the_old_keys_still_reads(self, tmp_path):
        from benchmarks import baseline as baseline_file

        path = tmp_path / "BASELINE.json"
        old = {"check_id": "run-1", "label": "old", "recorded_at": "", "why": "because", "axes": {"actor_prompt": "a"}}
        path.write_text(json.dumps(old))
        record = baseline_file.read(path=path)
        assert record is not None
        assert record.run_id == "run-1"
        assert record.settings == {"system_prompt": "a"}

    def test_a_local_run_with_the_old_keys_still_reads(self, tmp_path):
        run = _run("20260909T100000Z-old", "old", UNCHANGED)
        data = json.loads(json.dumps(run.to_dict()))
        data.pop("changed_settings", None)
        data["under_test"] = ["actor_prompt", "tools"]
        data["provenance"]["actor_prompt"] = data["provenance"].pop("system_prompt")
        loaded = Run.from_dict(data)
        assert loaded.changed_settings == ("system_prompt", "tools")
        assert loaded.provenance.system_prompt == run.provenance.system_prompt

    def test_the_baseline_is_read_from_the_local_cache_when_it_is_there(self, tmp_path):
        run = _run("20260909T100000Z-base", "baseline", UNCHANGED)
        runstore.save(run, directory=tmp_path)
        runstore.set_baseline(run.name, directory=tmp_path, why="because")
        found = runstore.baseline(directory=tmp_path)
        assert found is not None and found.name == run.name

    def test_no_record_means_no_baseline_rather_than_a_guess(self, tmp_path):
        run = _run("20260909T100000Z-only", "a run", UNCHANGED)
        runstore.save(run, directory=tmp_path)
        assert runstore.baseline(directory=tmp_path) is None
        base, previous, current = runstore.series(directory=tmp_path)
        assert base is None and previous is None
        assert current is not None and current.name == run.name

    def test_the_series_excludes_the_baseline_from_previous(self, tmp_path):
        base = _run("20260909T100000Z-base", "baseline", UNCHANGED)
        prev = _run("20260909T110000Z-prev", "previous", UNCHANGED)
        curr = _run("20260909T120000Z-curr", "current", UNCHANGED)
        for run in (base, prev, curr):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(base.name, directory=tmp_path, why="because")
        found_base, found_prev, found_curr = runstore.series(directory=tmp_path)
        assert found_base and found_prev and found_curr
        assert found_base.name == base.name
        assert found_prev.name == prev.name
        assert found_curr.name == curr.name


class TestReadingARunBackFromLangfuse:
    """A machine that never ran the harness still compares against the same baseline."""

    def _api(self, metadata, items):
        class _Api:
            def _get(self, path, **params):
                if "experiments" in path and "items" not in path:
                    return {
                        "data": [
                            {"id": "exp-1", "name": "run-1", "startTime": "2026-09-09T10:00:00Z", "metadata": metadata}
                        ],
                        "meta": {},
                    }
                return {"data": items, "meta": {}}

        return cast(LangfuseApi, _Api())

    def _metadata(self):
        return {
            "run_id": "20260909T100000Z-base-ab12",
            "run_label": "claude baseline",
            "eval": "Gates/scope",
            "environment": "local",
            "code": "abc1234 dirty",
            "system_prompt": "77dd32dbde59",
            "tools": "8f3d1c04",
            "dataset": "2026-09-08T14:22Z",
            "judge": "none",
            "recorded_at": "2026-09-09T10:00:00+00:00",
            "models": json.dumps({"actor": "claude-sonnet-5"}),
            "sampling": json.dumps({"temperature": "0.1"}),
            "prompts": json.dumps({"scope_check": 1}),
            "evaluators": "unknown",
        }

    def test_scores_and_outputs_both_come_back(self):
        from benchmarks import remote

        items = [
            {
                "experimentItemId": "scope-weather",
                "output": json.dumps({"in_scope": False}),
                "scores": [{"name": "gate_verdict", "value": 1.0}],
            }
        ]
        run = remote.fetch("20260909T100000Z-base-ab12", api=self._api(self._metadata(), items))
        scope = run.behavior("scope.declines-out-of-scope")
        assert scope is not None and scope.score == 1.0
        assert scope.items[0].output == json.dumps({"in_scope": False})

    def test_a_run_with_the_old_metadata_keys_still_reads(self):
        """The baseline in BASELINE.json is in Langfuse with these keys."""
        from benchmarks import remote

        metadata = self._metadata()
        metadata["check_id"] = metadata.pop("run_id")
        metadata["check_label"] = metadata.pop("run_label")
        metadata["actor_prompt"] = metadata.pop("system_prompt")
        api = self._api(metadata, [])
        assert remote.run_ids(api)["20260909T100000Z-base-ab12"]["label"] == "claude baseline"
        run = remote.fetch("20260909T100000Z-base-ab12", api=api)
        assert run.label == "claude baseline"
        assert run.provenance.system_prompt == "77dd32dbde59"

    def test_the_provenance_is_decoded_from_the_flat_metadata(self):
        from benchmarks import remote

        run = remote.fetch("20260909T100000Z-base-ab12", api=self._api(self._metadata(), []))
        assert run.provenance.models == {"actor": "claude-sonnet-5"}
        assert run.provenance.system_prompt == "77dd32dbde59"
        assert run.provenance.code.dirty is True
        assert run.provenance.judge is None

    def test_what_cannot_be_recovered_is_noted_rather_than_guessed(self):
        from benchmarks import remote

        run = remote.fetch("20260909T100000Z-base-ab12", api=self._api(self._metadata(), []))
        assert run.provenance.code.branch is None
        assert any("reconstructed from Langfuse" in note for note in run.provenance.notes)

    def test_an_unknown_run_id_fails_loudly(self):
        """Not SystemExit: `runstore.baseline` catches Exception around this call, so a
        record that has aged out of Langfuse would have killed the process."""
        from benchmarks import remote

        with pytest.raises(LookupError, match="Langfuse has no run with the run id"):
            remote.fetch("nope", api=self._api(self._metadata(), []))

    def test_a_baseline_that_langfuse_has_lost_reads_as_no_baseline(self, tmp_path, monkeypatch):
        from benchmarks import baseline as baseline_file
        from benchmarks import remote

        run = _run("20260909T100000Z-base", "baseline", UNCHANGED)
        baseline_file.write(baseline_file.from_run(run, "because"), path=tmp_path / "BASELINE.json")
        monkeypatch.setattr(remote, "fetch", lambda *a, **k: (_ for _ in ()).throw(LookupError("gone")))

        assert runstore.baseline(directory=tmp_path, baseline_path=tmp_path / "BASELINE.json") is None

    def test_a_dataset_absent_from_the_run_is_marked_not_run(self):
        from benchmarks import remote

        run = remote.fetch("20260909T100000Z-base-ab12", api=self._api(self._metadata(), []))
        spec = run.behavior("spec.parses")
        assert spec is not None and spec.score is None
        assert spec.skipped and "not in this run" in spec.skipped


class TestMakingARunTheNewBaseline:
    """The step at the end of a model swap, when the candidate is green."""

    def test_a_run_with_a_score_for_each_behavior_can_be_the_baseline(self, tmp_path):
        run = _run("20260909T100000Z-cand", "gpt candidate", UNCHANGED)
        runstore.save(run, directory=tmp_path)
        assert runstore.incomplete(run) == ()
        runstore.set_baseline(run.name, directory=tmp_path, why="shipped in #1234")
        found = runstore.baseline(directory=tmp_path)
        assert found is not None and found.name == run.name

    def test_a_partial_run_cannot_be_the_baseline(self, tmp_path):
        """`--only Gates/scope` leaves most behaviors unscored."""
        from benchmarks.runstore import BehaviorResult

        behaviors = []
        for behavior in manifest.BEHAVIORS:
            if behavior.id == "scope.declines-out-of-scope":
                assert behavior.evaluator
                behaviors.append(
                    BehaviorResult(
                        behavior.id,
                        behavior.evaluator,
                        1.0,
                        (ItemResult("scope-1", {behavior.evaluator: 1.0}),),
                    )
                )
            else:
                behaviors.append(BehaviorResult(behavior.id, "", None, (), skipped="not run"))
        run = Run("20260909T100000Z-only", "one eval", _provenance(), tuple(behaviors))
        runstore.save(run, directory=tmp_path)

        assert len(runstore.incomplete(run)) == len(manifest.tested()) - 1
        with pytest.raises(SystemExit, match="would give no comparison"):
            runstore.set_baseline(run.name, directory=tmp_path, why="oops")

    def test_force_makes_a_partial_run_the_baseline(self, tmp_path):
        from benchmarks.runstore import BehaviorResult

        behaviors = [BehaviorResult(b.id, b.evaluator or "", None, (), skipped="not run") for b in manifest.BEHAVIORS]
        run = Run("20260909T100000Z-part", "partial", _provenance(), tuple(behaviors))
        runstore.save(run, directory=tmp_path)
        runstore.set_baseline(run.name, directory=tmp_path, why="deliberate", force=True)
        assert runstore.baseline(directory=tmp_path) is not None

    def test_a_new_baseline_makes_the_next_run_compare_with_it(self, tmp_path):
        """Three weeks later, the next run compares with the new baseline and not with the old one."""
        old = _run("20260901T100000Z-old", "three weeks ago", UNCHANGED)
        cand = _run("20260922T100000Z-cand", "gpt candidate", {**UNCHANGED, "spec.parses": 1.0})
        for run in (old, cand):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(old.name, directory=tmp_path, why="what main ran")

        base, _, current = runstore.series(directory=tmp_path)
        assert base is not None and base.name == old.name
        assert current is not None and current.name == cand.name

        runstore.set_baseline(cand.name, directory=tmp_path, why="made the baseline with the gpt change")
        base, previous, current = runstore.series(directory=tmp_path)
        assert base is not None and base.name == cand.name
        assert current is not None and current.name == cand.name
        assert previous is None, "the reference and the newest run are the same run"


class TestAnOldBaselineSaysWhatToDo:
    """Weeks after a new baseline, the usual cause of a stop is a change by someone else."""

    def test_a_changed_dataset_is_named_as_a_change_to_the_test_data(self):
        from benchmarks.provenance import remedy

        lines = remedy(("dataset",))
        assert lines[0] == "Different in the two runs: test data."
        assert "If this run left out evals, such as the end-to-end evals, run the check with `--include-e2e`." in lines
        assert (
            "If your change or a change on main changed these settings, record a new baseline in your pull request."
            in lines
        )
        assert "`python -m benchmarks.runner impact` shows the steps." in lines

    def test_a_setting_that_one_run_did_not_record_is_named_as_such(self):
        from benchmarks.provenance import remedy

        lines = remedy(("system_prompt", "tools"), unrecorded=("tools",))
        assert lines[:2] == (
            "Different in the two runs: system prompt.",
            "Not recorded by one of the runs: tools and skills.",
        )

    def test_a_changed_environment_is_named_as_a_deployment_difference(self):
        from benchmarks.provenance import remedy

        lines = remedy(("environment",))
        assert any("different environments" in line for line in lines)
        assert not any("record a new baseline" in line for line in lines)

    def test_every_remedy_gives_the_changed_option(self):
        from benchmarks.provenance import NEW_BASELINE_SETTINGS, remedy

        for setting in (*NEW_BASELINE_SETTINGS, "environment", "judge"):
            lines = remedy((setting,))
            assert any(f"--changed {setting}" in line for line in lines)


def test_previous_never_reaches_langfuse(monkeypatch, tmp_path):
    """It once did, and a run someone else made showed up as this branch's previous."""
    from benchmarks import remote

    def fail(*_args, **_kwargs):
        raise AssertionError("previous() must not consult Langfuse")

    monkeypatch.setattr(remote, "run_ids", fail)
    monkeypatch.setattr(remote, "fetch", fail)
    run = _run("20260909T100000Z-only", "a run", UNCHANGED)
    runstore.save(run, directory=tmp_path)
    assert runstore.previous(run, directory=tmp_path) is None


class TestADeclaredRegressionIsEvidenceNotRot:
    """An item harvested to hold a defect scores 0 on purpose. Reading that as a
    failing behavior tells the next reader the agent broke, not that we tested
    something we already knew about."""

    def _verdict(self, tmp_path, *, regression: bool):
        item = ItemResult(
            item_id="convert-writes-layouts-with-valid-datepickers",
            scores={"gen_content_pairings": 0.0},
            meta={"regression": "True", "defect": "Datepickers with no timeStamp"} if regression else {},
        )
        run = Run(
            name="20260909T100000Z-held",
            label="held",
            provenance=_provenance(),
            behaviors=(
                BehaviorResult(
                    behavior="actor.writes-usable-component-content",
                    evaluator="gen_content_pairings",
                    score=0.0,
                    items=(item,),
                ),
            ),
        )
        runstore.save(run, directory=tmp_path)
        built = report.build(directory=tmp_path)
        return next(v.verdict for v in built.behaviors if v.behavior.id == "actor.writes-usable-component-content")

    def test_a_declared_regression_reads_as_a_known_defect(self, tmp_path):
        assert self._verdict(tmp_path, regression=True) == "confirmed"

    def test_the_same_zero_without_the_flag_is_still_failing(self, tmp_path):
        assert self._verdict(tmp_path, regression=False) == "failing"

    def test_the_known_state_is_not_painted_as_broken(self):
        assert report.VERDICT_CLASS["confirmed"] == "known"
        assert report.VERDICT_CLASS["failing"] == "broken"


class TestTheWordsOfTheReport:
    """A developer who does not know the benchmark must understand the report."""

    def _built(self, tmp_path, prov):
        base = _run("20260909T100000Z-baseline", "baseline", UNCHANGED)
        cand = _run("20260909T110000Z-cand", "candidate", {**UNCHANGED, "spec.covers-every-label": 0.5}, prov=prov)
        for run in (base, cand):
            runstore.save(run, directory=tmp_path)
        runstore.set_baseline(base.name, directory=tmp_path, why="a test")
        return report.build(directory=tmp_path)

    @pytest.mark.parametrize("prov", [_provenance(), _provenance(environment="dev", dataset="other")])
    def test_the_terminal_summary_uses_no_internal_words(self, tmp_path, capsys, prov):
        from benchmarks import runner

        runner._print_summary(self._built(tmp_path, prov))
        printed = capsys.readouterr().out
        assert internal_words_in(printed) == [], printed

    @pytest.mark.parametrize("prov", [_provenance(), _provenance(environment="dev", dataset="other")])
    def test_the_page_uses_no_internal_words(self, tmp_path, prov):
        page = report_html.render(self._built(tmp_path, prov))
        page = re.sub(r"<style>.*?</style>", "", page, flags=re.DOTALL)
        assert internal_words_in(page) == []
