#!/usr/bin/env python3
"""Writes the OpenAPI document the iOS client is generated from.

Two things ASP.NET writes that Swift OpenAPI Generator reads poorly are rewritten; everything else is copied as is:

- A nullable reference, `oneOf: [{type: null}, {$ref: ...}]`, which the generator skips (dropping the property),
  becomes the plain `$ref`, dropped from its schema's `required`, so the property is optional instead of missing.
- A string enum without a `type` (such as `ClipVideoStatus`), which the generator reads as any JSON value, is given
  `type: string`, so it becomes a Swift enum.

Usage: prepare-openapi.py <source.json> <destination.json>
"""
import json
import sys


def nullable_ref(schema):
    if not isinstance(schema, dict) or set(schema) - {"oneOf", "description"}:
        return None
    options = schema.get("oneOf")
    if not isinstance(options, list) or len(options) != 2:
        return None
    refs = [option for option in options if isinstance(option, dict) and set(option) == {"$ref"}]
    nulls = [option for option in options if option == {"type": "null"}]
    return refs[0] if len(refs) == 1 and len(nulls) == 1 else None


def rewrite(node):
    if isinstance(node, list):
        return [rewrite(item) for item in node]
    if not isinstance(node, dict):
        return node
    node = {key: rewrite(value) for key, value in node.items()}
    enum = node.get("enum")
    if "type" not in node and isinstance(enum, list) and enum and all(isinstance(value, str) for value in enum):
        node["type"] = "string"
    properties = node.get("properties")
    if isinstance(properties, dict):
        nullable = []
        for name, schema in properties.items():
            ref = nullable_ref(schema)
            if ref is not None:
                properties[name] = dict(ref)
                nullable.append(name)
        if nullable and isinstance(node.get("required"), list):
            node["required"] = [name for name in node["required"] if name not in nullable]
    return node


def main():
    source, destination = sys.argv[1], sys.argv[2]
    with open(source, encoding="utf-8") as file:
        document = json.load(file)
    with open(destination, "w", encoding="utf-8") as file:
        json.dump(rewrite(document), file, indent=2)
        file.write("\n")


if __name__ == "__main__":
    main()
