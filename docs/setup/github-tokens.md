# Making Wren's two GitHub tokens

Wren reads GitHub with two fine-grained tokens made for it alone: one owned by `midavis1111` (GitHub personal)
and one owned by the `laurenshope` org (GitHub work). Each is read-only: Actions, Contents and Metadata, on all
repos, with an expiry date. Wren encrypts each one to your Windows sign-in when you paste it, and never shows it
again.

GitHub moves these screens now and then. If a label below doesn't match, look for the nearest one with the same
meaning.

## 1. Let the laurenshope org take fine-grained tokens (once)

1. On github.com, open the **laurenshope** org, then **Settings** (top bar of the org page).
2. In the left menu, under **Third-party Access**, choose **Personal access tokens**, then **Settings**.
3. Under **Fine-grained personal access tokens**, choose **Allow access via fine-grained personal access tokens**.
4. Under **Require approval of fine-grained personal access tokens**, either:
   - choose **Do not require administrator approval**, or
   - leave approval on, and do step 3.7 below once the work token is made.
5. If the page sets a **maximum lifetime** for tokens, note it: the work token's expiry must fit inside it.
6. Press **Save**. You should see the policy saved at the top of the page.

## 2. The personal token (midavis1111)

1. On github.com, open your picture (top right), then **Settings**.
2. At the bottom of the left menu, choose **Developer settings**, then **Personal access tokens**, then
   **Fine-grained tokens**.
3. Press **Generate new token**.
4. Fill it in:
   - **Token name:** `Wren read · personal`
   - **Resource owner:** `midavis1111`
   - **Expiration:** a date, not "No expiration" (90 days is a good rhythm; Settings warns 7 days before).
   - **Repository access:** **All repositories**.
5. Under **Permissions**, **Repository permissions**, set:
   - **Actions:** Read-only
   - **Contents:** Read-only
   - **Metadata:** Read-only (GitHub sets this one itself)
   - Leave everything else at **No access**, and every **Account permission** at **No access**.
6. Press **Generate token**. GitHub shows the token once: copy it now.
7. In Wren, open **Settings**, **Add an account** (or **Connect GitHub** on day one), **GitHub**, paste the token
   and press **Check and save**. You should see "Connected as midavis1111" and "Can see N repos in midavis1111".

## 3. The work token (laurenshope)

1. Do steps 2.1 to 2.3 again.
2. Fill it in:
   - **Token name:** `Wren read · work`
   - **Resource owner:** `laurenshope` (only shows once step 1 is done)
   - **Expiration:** a date, inside the org's maximum lifetime if it set one.
   - **Repository access:** **All repositories**.
3. Set the same permissions as step 2.5: Actions, Contents and Metadata read-only, nothing else.
4. Press **Generate token** (or **Generate token and request access** when the org wants approval) and copy it.
5. If the org wants approval: open the **laurenshope** org, **Settings**, **Personal access tokens**,
   **Pending requests**, open `Wren read · work`, and press **Approve**.
6. In Wren, add it as in step 2.7. You should see "Can see N repos in laurenshope".

## When a token runs out

Make a new one the same way, then in Wren open the account and press **Replace the token**. Wren checks the new token
before it swaps it in; a failed check keeps the old one. Delete the old token on GitHub afterwards
(**Fine-grained tokens**, the token, **Delete**).
