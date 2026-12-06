"""Choose the next Qubo semantic version using tags from the current branch."""
import argparse
import os
import re
import subprocess

def git(*args):
    return subprocess.check_output(["git", *args], encoding="utf-8").strip()

def choose(tags, messages, beta_number=None, exact_tag=None):
    if exact_tag and beta_number is None:
        return exact_tag.removeprefix("qubo-v")
    stable = [tuple(map(int, tag[6:].split("."))) for tag in tags if re.fullmatch(r"qubo-v\d+\.\d+\.\d+", tag)]
    if not stable:
        numbers = (1, 0, 0)
    else:
        major, minor, patch = max(stable)
        if re.search(r"^BREAKING CHANGE:|^\w+(?:\([^)]+\))?!:", messages, re.MULTILINE):
            numbers = (major + 1, 0, 0)
        elif re.search(r"^feat(?:\([^)]+\))?:", messages, re.MULTILINE):
            numbers = (major, minor + 1, 0)
        else:
            numbers = (major, minor, patch + 1)
    result = ".".join(map(str, numbers))
    return result + (f"-beta.{beta_number}" if beta_number is not None else "")

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--beta-number", type=int)
    args = parser.parse_args()
    tags = git("tag", "--merged", "HEAD", "--list", "qubo-v*").splitlines()
    stable = [tag for tag in tags if re.fullmatch(r"qubo-v\d+\.\d+\.\d+", tag)]
    latest = max(stable, key=lambda tag: tuple(map(int, tag[6:].split("."))), default=None)
    messages = git("log", "--format=%B", f"{latest}..HEAD" if latest else "HEAD", "--", "chatgpt/")
    at_head = latest if latest and latest in git("tag", "--points-at", "HEAD").splitlines() else None
    version = choose(tags, messages, args.beta_number, at_head)
    print(version)
    if "GITHUB_OUTPUT" in os.environ:
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
            print(f"version={version}", file=f)
