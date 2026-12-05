#!/usr/bin/env python3
"""Writes the OpenAPI document the iOS client is generated from.

ASP.NET writes a nullable reference as `oneOf: [{type: null}, {$ref: ...}]`, which Swift OpenAPI Generator skips
(dropping the property). This rewrites each one as the plain `$ref` and drops it from its schema's `required`, so the
generated property is optional instead of missing. Everything else is copied as is.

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
