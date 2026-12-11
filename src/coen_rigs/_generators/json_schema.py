from pathlib import Path
from typing import Union
import json
import pydantic

import coen_rigs.core.base as _core_dt


def _collect_fields(*modules):
    fields = {}
    for mod in modules:
        for name in getattr(mod, "__all__", []):
            cls = getattr(mod, name)
            if isinstance(cls, type):
                fields[name] = (cls, ...)
    return fields


DataTypes = pydantic.create_model("DataTypes", **_collect_fields(_core_dt))

SCHEMA_ROOT = Path("./src/coen_rigs/schemas")


def main():
    models = [DataTypes]
    model = pydantic.RootModel[Union[tuple(models)]]

    schema = model.model_json_schema(union_format="primitive_type_array")
    schema.pop("properties", None)
    Path(f"{SCHEMA_ROOT}/data_types.json").write_text(json.dumps(schema, indent=2))


if __name__ == "__main__":
    main()
