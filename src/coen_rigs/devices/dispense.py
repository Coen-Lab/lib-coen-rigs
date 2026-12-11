"""The committed settings file of a dispense calibration.

In devices, not core, because it joins a procedure (`coen_rigs.core.calibration`) to a device model.
"""

from pydantic import Field

from coen_rigs.core.calibration import CalibrationSchema, DispenseProcedure
from coen_rigs.devices.serial_balance import SerialBalance


class DispenseCalibration(CalibrationSchema):
    """What an experiment repository commits as `config/<dispenser>-calibration.yml`.

    A calibration workflow deserialises it with the Core `DeserializeFromYaml` and runs the
    procedure; the balance port is set on the workflow at run time.
    """

    procedure: DispenseProcedure = Field(description="What to fire and how to weigh it.")
    balance: SerialBalance = Field(default=SerialBalance(), description="The balance's serial protocol.")
