# Making Wren's two AWS profiles

Wren reads AWS as two IAM users made for it alone, each with a policy that only reads CodePipeline, CodeBuild,
those builds' CloudWatch logs and, on Lauren's Hope, the Elastic Beanstalk deploys its pipelines run:

| Profile | Account | Region |
|---|---|---|
| `wren-laurenshope` | Lauren's Hope, `083728616419` | `us-west-2` |
| `wren-morningword` | Morning Word, `829353080913` | `us-east-1` |

Wren stores only the profile name and region. The keys stay in the AWS CLI's own files on this PC
(`%USERPROFILE%\.aws\credentials`), where `aws configure` puts them. Wren never copies them anywhere.

The AWS Console moves things now and then. If a label below doesn't match, look for the nearest one with the same
meaning.

## 1. The Lauren's Hope user

Signed in to the Lauren's Hope account (`083728616419`) in the Console:

1. Open **IAM**, then **Policies** in the left menu, then press **Create policy**.
2. Choose the **JSON** tab, delete what's there, and paste the policy below. Press **Next**.
3. **Policy name:** `WrenReadPipelines`. **Description:** `Wren: read pipelines, builds, logs and Beanstalk deploys`. Press
   **Create policy**. You should see "Policy WrenReadPipelines created".
4. Open **Users** in the left menu, then press **Create user**.
5. **User name:** `wren-laurenshope`. Leave **Provide user access to the AWS Management Console** unticked. Press
   **Next**.
6. Choose **Attach policies directly**, search for `WrenReadPipelines`, tick it, and press **Next**, then
   **Create user**.
7. Open the new user, then the **Security credentials** tab, and under **Access keys** press **Create access key**.
8. Choose **Command Line Interface (CLI)**, tick the confirmation, press **Next**, then **Create access key**.
9. Leave this page open: it shows the secret access key once. Do step 3 now.

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "ListPipelines",
      "Effect": "Allow",
      "Action": "codepipeline:ListPipelines",
      "Resource": "*"
    },
    {
      "Sid": "ReadPipelines",
      "Effect": "Allow",
      "Action": [
        "codepipeline:GetPipeline",
        "codepipeline:GetPipelineState",
        "codepipeline:GetPipelineExecution",
        "codepipeline:ListPipelineExecutions",
        "codepipeline:ListActionExecutions"
      ],
      "Resource": "arn:aws:codepipeline:us-west-2:083728616419:*"
    },
    {
      "Sid": "ReadBuilds",
      "Effect": "Allow",
      "Action": [
        "codebuild:BatchGetBuilds",
        "codebuild:BatchGetProjects",
        "codebuild:ListBuildsForProject"
      ],
      "Resource": "arn:aws:codebuild:us-west-2:083728616419:project/*"
    },
    {
      "Sid": "ReadBuildLogs",
      "Effect": "Allow",
      "Action": [
        "logs:GetLogEvents",
        "logs:FilterLogEvents"
      ],
      "Resource": [
        "arn:aws:logs:us-west-2:083728616419:log-group:/aws/codebuild/*",
        "arn:aws:logs:us-west-2:083728616419:log-group:/aws/codebuild/*:*"
      ]
    },
    {
      "Sid": "ReadBeanstalkDeploys",
      "Effect": "Allow",
      "Action": [
        "elasticbeanstalk:DescribeEvents",
        "elasticbeanstalk:DescribeEnvironments",
        "elasticbeanstalk:DescribeEnvironmentHealth",
        "elasticbeanstalk:DescribeInstancesHealth"
      ],
      "Resource": "*"
    }
  ]
}
```

Every Lauren's Hope CodeBuild project logs to its default group, `/aws/codebuild/<project>`, so the `ReadBuildLogs`
statement covers all of them. Who-am-I (STS GetCallerIdentity) needs no permission.

`ReadBeanstalkDeploys` lets Ops show where a pipeline's Beanstalk deploy stands (spec #62): its events, and how many
servers are up (`DescribeEvents`, `DescribeInstancesHealth`; the past six weeks of events give its finish time). Not all of Beanstalk's describe actions can be limited to one environment, so it is `*`; the four
actions only read. Without it, pipelines show as before, with no deploy progress.

### Adding Beanstalk to a policy made before Dec 11, 2026

The `WrenReadPipelines` policy made before then has no `ReadBeanstalkDeploys` statement. To add it, signed in to the
Lauren's Hope account (`083728616419`) in the Console:

1. Open **IAM**, then **Policies** in the left menu, and search for `WrenReadPipelines`. Open it.
2. Press **Edit**, then choose the **JSON** tab.
3. Delete what's there and paste the whole policy above. Press **Next**.
4. Press **Save changes**. You should see "Policy WrenReadPipelines updated". (The description can't be changed on an
   existing policy; the old one is fine.)

Wren picks it up on its next read, within 15 seconds; no restart. The next deploy shows its step under the run.

## 2. The Morning Word user

Signed in to the Morning Word account (`829353080913`), do steps 1.1 to 1.9 again, with:

- **User name:** `wren-morningword`
- The same policy, with `us-west-2` changed to `us-east-1` and `083728616419` changed to `829353080913` everywhere:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "ListPipelines",
      "Effect": "Allow",
      "Action": "codepipeline:ListPipelines",
      "Resource": "*"
    },
    {
      "Sid": "ReadPipelines",
      "Effect": "Allow",
      "Action": [
        "codepipeline:GetPipeline",
        "codepipeline:GetPipelineState",
        "codepipeline:GetPipelineExecution",
        "codepipeline:ListPipelineExecutions",
        "codepipeline:ListActionExecutions"
      ],
      "Resource": "arn:aws:codepipeline:us-east-1:829353080913:*"
    },
    {
      "Sid": "ReadBuilds",
      "Effect": "Allow",
      "Action": [
        "codebuild:BatchGetBuilds",
        "codebuild:BatchGetProjects",
        "codebuild:ListBuildsForProject"
      ],
      "Resource": "arn:aws:codebuild:us-east-1:829353080913:project/*"
    },
    {
      "Sid": "ReadBuildLogs",
      "Effect": "Allow",
      "Action": [
        "logs:GetLogEvents",
        "logs:FilterLogEvents"
      ],
      "Resource": [
        "arn:aws:logs:us-east-1:829353080913:log-group:/aws/codebuild/*",
        "arn:aws:logs:us-east-1:829353080913:log-group:/aws/codebuild/*:*"
      ]
    }
  ]
}
```

On Dec 3, 2026, Morning Word had **no pipelines in us-east-1**, so Wren will say "0 pipelines in us-east-1" there.
Its one CodeBuild project, `ccdemo-cb1`, logs to its own group, `ccdemo-cb1-group`, which this policy leaves out.

## 3. Put each profile on this PC

For each user, with its access key page still open, run this in PowerShell and paste the key ID and secret key when
asked. Give the region from the table above, and press Enter for the output format:

```powershell
aws configure --profile wren-laurenshope
```

```powershell
aws configure --profile wren-morningword
```

This writes the keys to `%USERPROFILE%\.aws\credentials`, and the region to `%USERPROFILE%\.aws\config`, as:

```ini
# %USERPROFILE%\.aws\config
[profile wren-laurenshope]
region = us-west-2

[profile wren-morningword]
region = us-east-1
```

```ini
# %USERPROFILE%\.aws\credentials (written by aws configure; never in a repo)
[wren-laurenshope]
aws_access_key_id = AKIA...
aws_secret_access_key = ...

[wren-morningword]
aws_access_key_id = AKIA...
aws_secret_access_key = ...
```

Then close the Console's access key page.

**To check a profile from the CLI first (optional):** the CLI needs the certificate bundle, because Norton intercepts
TLS. Run these two in the same PowerShell window. You should see the account number and
`user/wren-laurenshope`:

```powershell
$env:AWS_CA_BUNDLE = "$env:USERPROFILE\.aws\windows-ca-bundle.pem"
```

```powershell
aws sts get-caller-identity --profile wren-laurenshope
```

Wren itself doesn't need the bundle: the .NET AWS SDK trusts the Windows certificate store, where Norton puts its
certificate.

## 4. Add them in Wren

1. In Wren, open **Settings**, **Add an account** (or **Connect AWS** on day one), then **AWS**.
2. Pick `wren-laurenshope` from **Profile**. The region fills in from the config (`us-west-2`). Press **Check and
   save**. You should see "Connected to account 0837 2861 6419" and "16 in us-west-2".
3. Do the same for `wren-morningword` (`us-east-1`). You should see "Connected to account 8293 5308 0913".

If the check says **No profile ... on this PC**, the profile isn't in `%USERPROFILE%\.aws\config` (step 3). If it
says **Not allowed to read pipelines**, the policy isn't attached to the user, or the user's keys belong to a
different account.

## Rotating a key

In the Console, open the user, **Security credentials**, **Create access key** (a user can have two), and run
`aws configure --profile <name>` again with the new key. In Wren, open the account and press **Check now**: it
should stay OK. Then go back to the Console and set the old key to **Inactive**, then **Delete** it.
