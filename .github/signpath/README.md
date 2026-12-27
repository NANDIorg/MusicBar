# Signing a MusicBar release

The [public policy](../../CODE_SIGNING.md) covers both executables. The release workflow is prepared for the [SignPath GitHub integration](https://docs.signpath.io/trusted-build-systems/github). A successful build on `main` does not mean signing is active.

## One-time setup after Foundation approval

1. Enable MFA for SignPath. Link the approved project to the GitHub connector for `NANDIorg/MusicBar`. Restrict release signing to this repository, the Windows release workflow and reviewed version tags. Use only GitHub-hosted runners.
2. Register [ArtifactConfiguration.xml](ArtifactConfiguration.xml) in the SignPath project. The GitHub artifact is a ZIP with both EXEs at its root. The workflow supplies the required four-part `version` parameter. Check that the release policy uses this configuration and requires manual approval from NANDIorg for every request.
3. Configure these GitHub Actions **variables** with values from the approved SignPath project.

   | Variable | Value |
   | --- | --- |
   | `SIGNPATH_ORGANIZATION_ID` | Organization ID |
   | `SIGNPATH_PROJECT_SLUG` | Project slug |
   | `SIGNPATH_SIGNING_POLICY_SLUG` | Release signing policy slug |
   | `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG` | Slug of the registered ZIP configuration |

4. Save the submitter-only token as the Actions **secret** `SIGNPATH_API_TOKEN`. Never commit the token, give it approval rights or put it in workflow logs.

## Each release

1. Set the assembly version in [ProductInfo.cs](../../src/ProductInfo.cs) to `X.Y.Z.0`. Review the changes since the last release and the [release notes](../release-notes.md). Wait for the branch build to pass.
2. Push a tag `vX.Y.Z` on that reviewed commit. The workflow checks the version, runs the USB tests and submits both files together. For a retry, rerun the workflow for the same reviewed tag. Running it on a branch only tests the build.
3. In SignPath, check the repository, workflow, tag, commit, file names and version. Approve only the intended build. The workflow waits up to one hour. If it times out, check the status of the earlier request before retrying.
4. Confirm the GitHub release includes both verified EXEs and `SHA256SUMS.txt`. After the first successful signing, update the status on the home page and in the policy to link to that release. Leave older unsigned versions clearly identified.
