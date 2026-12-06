import os
project_dir = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
saved_dir = os.path.join(project_dir, 'Saved')
for script_name in ('start_ue_background_bridge.py', 'install_vr_camera_follow.py', 'install_dialogue_a_callback.py'):
    script_path = os.path.join(saved_dir, script_name)
    if os.path.isfile(script_path):
        with open(script_path, 'r', encoding='utf-8') as script_file:
            script_scope = {'__file__': script_path}
            exec(compile(script_file.read(), script_path, 'exec'), script_scope, script_scope)
