"""coen_rigs.zapit.bank: the edges of reading a bank that a mutation run found untested."""

import numpy as np
import pytest

from coen_rigs.zapit import bank


@pytest.mark.parametrize("laser_rows", [3, 5])
def test_a_bin_of_another_size_than_its_index_is_refused(laser_rows):
    raw = np.zeros(2 * bank.SCAN_CHANNELS + 4, dtype=bank.DTYPE).tobytes()
    assert bank.split_bank({"scan_rows": 2, "laser_rows": 4}, raw).laser.shape == (4,)
    with pytest.raises(ValueError, match="does not match its index"):
        bank.split_bank({"scan_rows": 2, "laser_rows": laser_rows}, raw)
