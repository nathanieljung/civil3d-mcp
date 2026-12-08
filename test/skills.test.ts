import { test, describe } from "node:test";
import assert from "node:assert/strict";
import * as fs from "fs";
import * as path from "path";
import { fileURLToPath } from "url";
import {
  extractYamlParameters,
  extractYamlValue,
  findSkillFiles,
  getSkills,
  parseSkillContent,
  parseSkillFile,
} from "../src/tools/skillsTool.js";

// Compiled to build-test/test/, so the repo root is two levels up
const REPO_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const SKILLS_DIR = path.join(REPO_ROOT, "skills");

const SAMPLE = [
  "---",
  "name: station_offset",
  "category: alignments",
  "description: Convert between station+offset and X,Y",
  "requires_write: false",
  "parameters:",
  "  - name: alignmentName",
  "    type: string",
  "    required: true",
  "  - name: station",
  "    type: double",
  "    required: false",
  "    description: Station value",
  "---",
  "",
  "# Station / offset",
  "",
  "```csharp",
  "return 1;",
  "```",
  "",
].join("\n");

describe("parseSkillContent", () => {
  test("reads the frontmatter fields", () => {
    const skill = parseSkillContent(SAMPLE, "x/station_offset.skill.md");
    assert.ok(skill);
    assert.equal(skill.metadata.name, "station_offset");
    assert.equal(skill.metadata.category, "alignments");
    assert.equal(skill.metadata.description, "Convert between station+offset and X,Y");
    assert.equal(skill.metadata.requires_write, false);
  });

  test("reads the parameter list", () => {
    const skill = parseSkillContent(SAMPLE, "x.skill.md");
    assert.deepEqual(skill?.metadata.parameters, [
      { name: "alignmentName", type: "string", required: true, description: undefined },
      { name: "station", type: "double", required: false, description: "Station value" },
    ]);
  });

  test("keeps the markdown body, trimmed", () => {
    const skill = parseSkillContent(SAMPLE, "x.skill.md");
    assert.ok(skill?.content.startsWith("# Station / offset"));
    assert.ok(skill?.content.endsWith("```"));
  });

  test("parses files with Windows (CRLF) line endings", () => {
    // Git for Windows checks files out with CRLF (core.autocrlf=true)
    const skill = parseSkillContent(SAMPLE.replace(/\n/g, "\r\n"), "x.skill.md");
    assert.ok(skill, "a CRLF skill file should parse");
    assert.equal(skill.metadata.name, "station_offset");
    assert.equal(skill.metadata.category, "alignments");
    assert.equal(skill.metadata.parameters.length, 2);
    assert.equal(skill.metadata.parameters[1].description, "Station value");
  });

  test("returns null without frontmatter", () => {
    assert.equal(parseSkillContent("# Just markdown\n", "x.skill.md"), null);
  });

  test("falls back to the file name and defaults", () => {
    const skill = parseSkillContent("---\nrequires_write: true\n---\nbody", "dir/my_skill.skill.md");
    assert.equal(skill?.metadata.name, "my_skill");
    assert.equal(skill?.metadata.category, "general");
    assert.equal(skill?.metadata.description, "");
    assert.equal(skill?.metadata.requires_write, true);
    assert.deepEqual(skill?.metadata.parameters, []);
  });
});

describe("YAML helpers", () => {
  test("extractYamlValue finds a key at the start of a line", () => {
    assert.equal(extractYamlValue("name: a\ncategory: b", "category"), "b");
    assert.equal(extractYamlValue("name: a", "missing"), undefined);
  });

  test("extractYamlParameters returns [] without a parameters section", () => {
    assert.deepEqual(extractYamlParameters("name: a\ncategory: b"), []);
  });
});

describe("skills in the repo", () => {
  const files = findSkillFiles(SKILLS_DIR);

  test("finds the skill files", () => {
    assert.ok(files.length > 0, `no .skill.md files under ${SKILLS_DIR}`);
    assert.ok(files.every((f) => f.endsWith(".skill.md")));
  });

  for (const file of files) {
    const rel = path.relative(SKILLS_DIR, file).replace(/\\/g, "/");
    test(`${rel} parses with a name, category and description`, () => {
      const skill = parseSkillFile(file);
      assert.ok(skill, "frontmatter could not be parsed");
      assert.equal(skill.metadata.name, path.basename(file, ".skill.md"), "name should match the file name");
      assert.equal(skill.metadata.category, path.basename(path.dirname(file)), "category should match the folder");
      assert.ok(skill.metadata.description.length > 0, "description is empty");
      assert.ok(skill.content.length > 0, "body is empty");
    });
  }

  test("skill names are unique", () => {
    const names = getSkills(undefined, undefined, SKILLS_DIR).map((s) => s.metadata.name);
    assert.equal(new Set(names).size, names.length);
  });

  test("every skill file in the repo is returned by getSkills", () => {
    assert.equal(getSkills(undefined, undefined, SKILLS_DIR).length, files.length);
  });
});

describe("getSkills filters", () => {
  test("by category, ignoring case", () => {
    const skills = getSkills("SURFACES", undefined, SKILLS_DIR);
    assert.ok(skills.length > 0);
    assert.ok(skills.every((s) => s.metadata.category === "surfaces"));
  });

  test("by search query over name, description and category", () => {
    const skills = getSkills(undefined, "volume", SKILLS_DIR);
    assert.ok(skills.some((s) => s.metadata.name === "surface_volume"));
  });

  test("returns nothing for a missing folder", () => {
    assert.deepEqual(getSkills(undefined, undefined, path.join(SKILLS_DIR, "does-not-exist")), []);
  });
});

test("SKILLS_DIR used by the test matches the repo layout", () => {
  assert.ok(fs.existsSync(SKILLS_DIR));
});
