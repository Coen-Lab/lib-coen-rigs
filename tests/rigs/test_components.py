"""The lab's rig parts (coen_rigs.components), read through the lab rig model."""
import json
import re
from pathlib import Path

import pytest
import yaml
from pydantic import ValidationError

from coen_rigs.components.harp_boards import HarpStepperDriver
from coen_rigs.components.projector import ProjectorLiveView
from coen_rigs.components.video import VideoEncoder
from coen_rigs.rigs.lab_rig import LabRig

RIG = {
    "rootPath": "C:\\Data\\B1",
    "rigId": "B1",
    "behaviorBoard": {"main": {"portName": "COM3", "usbSerial": "AB0M7PLB", "wiring": {"DO0": {"device": "CameraTrigger", "targets": ["Camera-Overhead"]}}}},
    "camera": {"overhead": {"discriminatorType": "SpinnakerCamera", "serialNumber": "12345"}},
}


def test_named_entries():
    rig = LabRig.model_validate(RIG)
    assert rig.behavior_board["main"].usb_serial == "AB0M7PLB"
    assert rig.camera["overhead"].root.live_view is None


def test_pixel_format_kept_by_the_camera_unless_set():
    assert LabRig.model_validate(RIG).camera["overhead"].root.pixel_format is None
    rig = LabRig.model_validate({**RIG, "camera": {"overhead": {"discriminatorType": "SpinnakerCamera", "serialNumber": "12345", "pixelFormat": "Mono8"}}})
    assert rig.camera["overhead"].root.pixel_format == "Mono8"
    # LogVideoFfmpeg writes 8-bit frames only.
    with pytest.raises(ValidationError):
        LabRig.model_validate({**RIG, "camera": {"overhead": {"discriminatorType": "SpinnakerCamera", "serialNumber": "12345", "pixelFormat": "Mono16"}}})



def test_each_camera_on_exactly_one_trigger_line():
    def rig(wiring):
        return {**RIG, "behaviorBoard": {"main": {"portName": "COM3", "usbSerial": "X", "wiring": wiring}}}

    face = {"DO0": {"device": "CameraTrigger", "targets": ["Camera-Face"]}}
    off_trigger = {"DO2": {"device": "CameraTrigger", "targets": ["Camera-Overhead"]}}
    twice = {line: {"device": "CameraTrigger", "targets": ["Camera-Overhead"]} for line in ("DO0", "DO1")}
    for wiring in ({}, face, off_trigger, twice):
        with pytest.raises(ValidationError, match="camera overhead is on"):
            LabRig.model_validate(rig(wiring))


def test_usb_serial_required():
    with pytest.raises(ValidationError):
        LabRig.model_validate({**RIG, "behaviorBoard": {"main": {"portName": "COM3"}}})


def test_wiring_by_channel_name():
    board = {
        "portName": "COM6",
        "usbSerial": "BG01WA0E",
        "pulseController": {"outputs": {"DO1": {"discriminatorType": "CalibratedPulse", "artefact": "calibration/RewardValve-Left.json"},
                                         "DO2": {"discriminatorType": "FixedPulse", "pulseWidthMs": 0},
                                         "DO3": {"discriminatorType": "FixedPulse", "pulseWidthMs": 0}}},
        "wiring": {
            "DIPort0": {"device": "Photodiode", "note": "sync square"},
            "DO0": {"device": "CameraTrigger", "targets": ["Camera-Overhead"]},
            "DO1": {"device": "RewardValve", "name": "left", "part": "?"},
        },
    }
    rig = LabRig.model_validate({**RIG, "behaviorBoard": {"main": board}})
    wiring = rig.behavior_board["main"].wiring
    assert wiring.di_port0.device == "Photodiode" and wiring.do1.name == "left"
    assert wiring.do2 is None, "a line left out is unknown"
    dumped = rig.model_dump(by_alias=True, exclude_none=True, mode="json")["behaviorBoard"]["main"]["wiring"]
    assert dumped == board["wiring"], "written back under the board's own channel names"


def test_wiring_optional_and_name_checked():
    no_camera = {key: value for key, value in RIG.items() if key != "camera"}
    plain = {**no_camera, "behaviorBoard": {"main": {"portName": "COM3", "usbSerial": "X"}}}
    assert LabRig.model_validate(plain).behavior_board["main"].wiring is None
    with pytest.raises(ValidationError):
        LabRig.model_validate({**RIG, "behaviorBoard": {"main": {
            "portName": "COM3", "usbSerial": "X", "wiring": {"DO1": {"device": "RewardValve", "name": "Left Valve"}}}}})
    with pytest.raises(ValidationError):
        LabRig.model_validate({**RIG, "behaviorBoard": {"main": {
            "portName": "COM3", "usbSerial": "X", "wiring": {"DO1": {"side": "left"}}}}})


def test_stepper_wiring_by_the_driver_s_names():
    entry = {"portName": "COM3", "usbSerial": "AQ03WRBF", "wiring": {
        "Motor0": {"device": "BaseTransverse"},
        "Motor1": {"device": "Radial", "side": "left"},
        "Input0": {"device": "BaseTransverseHome"}}}
    driver = HarpStepperDriver.model_validate(entry)
    assert driver.wiring.motor1.side.value == "left" and driver.wiring.motor2 is None
    assert driver.model_dump(by_alias=True, exclude_none=True, mode="json")["wiring"] == entry["wiring"]
    assert HarpStepperDriver.model_validate({"portName": "COM3"}).wiring is None
    with pytest.raises(ValidationError):
        HarpStepperDriver.model_validate({**entry, "wiring": {"Motor1": {"device": "Radial", "side": "middle"}}})


def test_rig_check_and_start_take_the_same_switches():
    # The rig check reads rig.yml with PyYAML's safe_load against the schema's boolean; Start (LickSpoutWiring.Switch,
    # test KeepPoweredPowersOnceAndNeverUnpowers) takes the unquoted words in its lists and refuses the rest.
    source = (Path(__file__).parents[2] / "src/CoenRigs.Devices/LickSpoutStage/LickSpoutWiring.cs").read_text(encoding="utf-8")
    words = {name: re.findall(r'"([^"]*)"', re.findall(rf"Yaml{name} = \{{([^}}]*)\}}", source)[0]) for name in ("True", "False", "Null")}
    def read(text):
        return yaml.safe_load(f"keepPowered: {text}")["keepPowered"]
    assert [read(w) for w in words["True"]] == [True] * 9 and [read(w) for w in words["False"]] == [False] * 9
    assert [read(w) for w in words["Null"]] == [None] * 5
    assert [read(w) for w in ("y", "n", "yEs", '"true"', "1")] == ["y", "n", "yEs", "true", 1], "neither a boolean nor null"
    defs = json.loads((Path(__file__).parents[2] / "src/coen_rigs/schemas/lab_rig.json").read_text(encoding="utf-8"))["$defs"]
    assert defs["HarpStepperDriver"]["properties"]["keepPowered"]["type"] == ["boolean", "null"]
    assert defs["MotorLine"]["properties"]["reversed"]["type"] == ["boolean", "null"]


def test_wiring_schema_lists_every_channel():
    schema = LabRig.model_json_schema(by_alias=True, mode="serialization")
    channels = list(schema["$defs"]["BoardWiring"]["properties"])
    assert channels[:4] == ["DIPort0", "DIPort1", "DIPort2", "DI3"] and len(channels) == 23
    assert {"DO0", "DO3", "AnalogInput1", "Rgb1"} <= set(channels)


def test_video_encoder_libx264_and_path_unless_set():
    assert LabRig.model_validate(RIG).video_encoder is None
    rig = LabRig.model_validate({**RIG, "videoEncoder": {"codec": "h264_qsv", "ffmpegPath": r"D:\ffmpeg\ffmpeg.exe"}})
    assert (rig.video_encoder.codec, rig.video_encoder.ffmpeg_path) == ("h264_qsv", r"D:\ffmpeg\ffmpeg.exe")
    assert LabRig.model_validate({**RIG, "videoEncoder": {}}).video_encoder.codec == "libx264"
    # codec: null in rig.yml is libx264, as CoenRigs.Video's VideoEncoder.Read takes it.
    assert LabRig.model_validate({**RIG, "videoEncoder": {"codec": None}}).video_encoder.codec == "libx264"
    # CoenRigs.Video's FfmpegVideoWriter knows these three alone.
    with pytest.raises(ValidationError):
        LabRig.model_validate({**RIG, "videoEncoder": {"codec": "hevc_nvenc"}})


def test_video_encoder_codec_is_a_string_in_the_schema_so_rig_yml_can_say_h264_nvenc():
    # An enum here generates a C# enum, and the workflow's YAML reader then refuses h264_nvenc at Start.
    codec = VideoEncoder.model_json_schema()["properties"]["codec"]
    assert codec["type"] == "string" and "enum" not in codec


def test_the_projector_live_view_s_rate_names_no_display_rate():
    # The projector renders at 240 Hz (core.task PROJECTOR_RENDER_HZ): the bound of 60 is the live view's own.
    assert ProjectorLiveView.model_fields["rate"].description == "Copies per second, at most 60."
