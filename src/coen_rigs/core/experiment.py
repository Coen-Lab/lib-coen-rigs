from pydantic import Field
from swc.aeon.schema import Experiment


class ExperimentRun(Experiment):
    """The base class for creating coen-rigs experiment models."""

    subject_id: str = Field(description="The subject id for this experiment.")
    session_id: str = Field(description="The session identifier.")
